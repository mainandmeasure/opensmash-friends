#nullable enable
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    // Online dots and invites, launcher to launcher: small UDP messages straight between two friends, no server.
    // Only addresses the player saved as friends are answered or listened to (and who asks to be added: Meet.cs). Both sides ping each other from the
    // same port, which also lets the messages through most home routers and Windows Firewall.
    public sealed partial class Presence : IDisposable
    {
        public const int DefaultPort = 39421;
        static readonly TimeSpan Fresh = TimeSpan.FromSeconds(75);

        readonly UdpClient _udp;
        readonly Func<IPAddress, bool> _known;
        readonly ConcurrentDictionary<string, DateTime> _seen = new();
        readonly ConcurrentDictionary<string, (IPAddress Ip, TaskCompletionSource<string> Answer)> _sent = new();   // by invite id
        readonly ConcurrentDictionary<string, (DateTime Since, int Count)> _rate = new();
        readonly ConcurrentDictionary<string, string> _state = new();
        volatile bool _closed;
        internal volatile LobbyVoice? Group;
        internal volatile VideoShare? Video;
        internal void SendGroup(IPEndPoint to, byte[] packet)
        {
            try { if (!_closed) _udp.Send(packet, packet.Length, to); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }

        /// <summary>what this launcher says it is doing: idle, hosting or playing</summary>
        public volatile string State = "idle";
        /// <summary>nobody has touched this PC for a while (said in a message of its own: older versions know the three words only)</summary>
        public volatile bool Away;
        readonly ConcurrentDictionary<string, bool> _away = new();
        /// <summary>the other game that is played here ("" for none, or when the player does not want it told)</summary>
        public volatile string Game = "";
        readonly ConcurrentDictionary<string, string> _game = new();
        public string GameOf(IPAddress ip) => Online(ip) && _game.TryGetValue(ip.ToString(), out var g) ? g : "";
        public bool AwayOf(IPAddress ip) => Online(ip) && _away.TryGetValue(ip.ToString(), out bool a) && a;
        /// <summary>this PC's port for a lobby: open, shut, or - (not known)</summary>
        public volatile string Port = "-";
        readonly ConcurrentDictionary<string, string> _doors = new();
        public string PortOf(IPAddress ip) => Online(ip) && _doors.TryGetValue(ip.ToString(), out var d) ? d : "-";
        public DateTime? SeenAt(IPAddress ip) => _seen.TryGetValue(ip.ToString(), out var t) ? t : null;

        public string StateOf(IPAddress ip) => Online(ip) && _state.TryGetValue(ip.ToString(), out var s) ? s : "";

        /// <summary>an invite as it came, before anyone looked whether it is taken</summary>
        public sealed record Received(IPEndPoint From, string Id, string Room, DateTime Expires);

        /// <summary>a friend's invite (raised off the window's thread). Whoever takes it says what became of it with Answer.</summary>
        public event Action<Received>? Invited;

        // What a friend's companion answers. Anything else, or nothing, is "not confirmed".
        public const string Shown = "shown", Waiting = "waiting", Again = "again", Limited = "limited", Expired = "expired";

        /// <summary>tests: two players on one PC, each at an address of this PC's own (127.x). Never another one</summary>
        internal static readonly IPAddress? Here = IPAddress.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_HERE"), out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && IPAddress.IsLoopback(ip) ? ip : null;

        public Presence(int port, Func<IPAddress, bool> known)
        {
            _known = known;
            _udp = new UdpClient(new IPEndPoint(Here ?? IPAddress.Any, port));
            _ = Listen();
        }

        public bool Online(IPAddress ip) => _seen.TryGetValue(ip.ToString(), out var t) && DateTime.UtcNow - t < Fresh;

        /// <summary>an address that this player has not confirmed yet: it learns that this PC is on, not what is done at it</summary>
        public Func<IPAddress, bool> Unsure { get; init; } = _ => false;
        string Says(IPAddress ip) => Unsure(ip) ? "idle" : State;

        public void Ping(IPEndPoint to) { Send(to, "ping " + Says(to.Address)); if (Unsure(to.Address)) return; Send(to, Away ? "away" : "here", 3); Send(to, "port " + Port, 3); Send(to, "game " + SteamGame.Packed(Game), 3); }

        /// <summary>sends an invite, a few times over, for as long as still() is so; the friend's answer to this one, "" when
        /// none came</summary>
        public async Task<string> InviteAsync(IPEndPoint to, string room, DateTime expires, Func<bool> still, int tries = 5, int waitMs = 1200)
        {
            string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sent[id] = (to.Address, answer);
            try
            {
                for (int i = 0; i < tries && !_closed && still(); i++)
                {
                    Send(to, "invite " + id + " " + room + " " + new DateTimeOffset(expires, TimeSpan.Zero).ToUnixTimeSeconds(), 2);
                    if (await Task.WhenAny(answer.Task, Task.Delay(waitMs)) == answer.Task) return answer.Task.Result;
                }
                return "";
            }
            finally { _sent.TryRemove(id, out _); }
        }

        // ---- messages and calls (OSF3). Each has an id of its own and is answered with "got <id> <what>", like an invite.

        /// <summary>kind: msg (a text), call (a new call's number), yes, no, bye (that call's number); add, key, in, plays, move: Meet.cs; knock: Join.cs; who, know, meet: Steam.cs; pic, bit: Pictures.cs; ask, rep: Reports.cs</summary>
        public sealed record Word(IPEndPoint From, string Kind, string Id, string Text);
        public event Action<Word>? Heard;
        public const int TextMax = 800;   // (bytes: with its frame it stays in one packet)

        /// <summary>says it until the friend's PC answers; its answer, "" when none came. still: whether it may still go there, asked before each time</summary>
        public async Task<string> TellAsync(IPEndPoint to, string kind, string text, Func<bool> still, int tries = 6, int waitMs = 700)
        {
            string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _sent[id] = (to.Address, answer);
            try
            {
                for (int i = 0; i < tries && !_closed && still(); i++)
                {
                    Send(to, kind + " " + id + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)), 3);
                    if (await Task.WhenAny(answer.Task, Task.Delay(waitMs)) == answer.Task) return answer.Task.Result;
                }
                return "";
            }
            finally { _sent.TryRemove(id, out _); }
        }

        // A legacy peer ignores unknown words. Require fresh evidence of life before reporting old.
        public async Task<string> KartAsync(IPEndPoint to, string invite, Func<bool> still, int waitMs = 700, string kind = "kart")
        {
            if (!still()) return "refused";
            var before = SeenAt(to.Address);
            Send(to, "ping " + Says(to.Address));
            string check = await TellAsync(to, "kartcheck", "1", still, 3, waitMs);
            if (!still()) return "refused";
            if (check != "kart1") return check == "" ? SeenAt(to.Address) != before ? "old" : "noanswer" : "refused";
            return await TellAsync(to, kind, invite, still, 5, waitMs) switch
            {
                "shown" => "shown", "waiting" or "sent" or "again" => "sent", "" => kind == "kart" ? "noanswer" : "old", _ => "refused"   // (it just answered the check)
            };
        }

        public void Answer(Word word, string what) => Send(word.From, "got " + word.Id + " " + what, 3);

        // ---- a running call's sound: "OSFV", the call's number (8 bytes), then VoiceCodec's packet

        volatile CallEnd? _call;
        sealed record CallEnd(IPEndPoint To, byte[] Head, Action<byte[]> Sound);

        /// <summary>number: 16 hexadecimal digits, as Hear lets them through</summary>
        public void OpenCall(IPEndPoint to, string number, Action<byte[]> sound) => _call = new CallEnd(to, Encoding.ASCII.GetBytes("OSFV").Concat(Convert.FromHexString(number)).ToArray(), sound);
        public void CloseCall() => _call = null;
        public void SendSound(byte[] packet)
        {
            if (_call is not { } c || _closed) return;
            try { _udp.Send(c.Head.Concat(packet).ToArray(), c.Head.Length + packet.Length, c.To); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }

        public void Answer(Received invite, string what) => Send(invite.From, "ack " + invite.Id + " " + what, 2);

        // (a friend's PC that goes wrong is not listened to without end)
        /// <summary>the maker's PC: bug reports come with pictures and videos, thousands of packets</summary>
        public volatile bool TakesBugs;
        // A packet of a large transfer: one this PC takes, or the answer to one it sent. They have a limit of their own.
        bool Bulk(IPAddress ip, string[] words) => words.Length == 4 && words[0] == "OSF3" && (words[1] == "bug" && TakesBugs || words[1] == "got" && _sent.TryGetValue(words[2], out var sent) && sent.Ip.Equals(ip)) && !TooMany(ip + " bulk", 8000);

        bool TooMany(string ip, int most)
        {
            var now = DateTime.UtcNow;
            var r = _rate.AddOrUpdate(ip, (now, 1), (_, x) => now - x.Since > TimeSpan.FromSeconds(10) ? (now, 1) : (x.Since, x.Count + 1));
            return r.Count > most;
        }

        // (OSF1: ping and pong, as every version has them; OSF2: invites with an id and an end; OSF3: away or here, and the game that is played: a version that does not know that word passes over it)
        void Send(IPEndPoint to, string message, int format = 1)
        {
            var bytes = Encoding.UTF8.GetBytes("OSF" + format + " " + message);
            try { _udp.Send(bytes, bytes.Length, to); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        async Task Listen()
        {
            while (!_closed)
            {
                UdpReceiveResult got;
                try { got = await _udp.ReceiveAsync(); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { await Task.Delay(100); continue; }   // (Windows: "port unreachable" comes back so)
                var from = got.RemoteEndPoint;
                if (!_known(from.Address))
                {   // (someone not in the list: only what Meet.cs takes, or the answer to something this PC sent there)
                    if (got.Buffer.Length <= 400 && got.Buffer.AsSpan().StartsWith("OSF3 "u8) && !TooMany("", 40)) Hear(from, Encoding.UTF8.GetString(got.Buffer).Split(' '), false);
                    continue;
                }
                if (got.Buffer.AsSpan().StartsWith("OSFG"u8))
                {
                    Group?.Receive(from, got.Buffer);
                    continue;
                }
                if (got.Buffer.AsSpan().StartsWith("OSFT"u8)) { Video?.Receive(from, got.Buffer); continue; }   // (the Arena TV)
                if (got.Buffer.Length > 12 && got.Buffer[3] == 'V' && got.Buffer[0] == 'O')
                {   // (only the one running call's, from its friend)
                    if (_call is { } c && c.To.Address.Equals(from.Address) && got.Buffer.Length <= 12 + VoiceCodec.PacketMax && got.Buffer.AsSpan(0, 12).SequenceEqual(c.Head)) c.Sound(got.Buffer[12..]);
                    continue;
                }
                if (got.Buffer.Length > (got.Buffer.AsSpan().StartsWith("OSF3 "u8) ? 1200 : 128)) continue;
                string ip = from.Address.ToString();
                var words = Encoding.UTF8.GetString(got.Buffer).Split(' ');
                if (words.Length < 2 || words[0] is not ("OSF1" or "OSF2" or "OSF3") || !Bulk(from.Address, words) && TooMany(words[0] == "OSF3" && Tennis.Word(words[1]) ? ip + " tennis" : ip, 100))   // (a picture is 15 of them, and 15 answers)
                    continue;
                _seen[ip] = DateTime.UtcNow;
                if (words[0] == "OSF3")
                {
                    if (words.Length == 2 && words[1] is "away" or "here") _away[ip] = words[1] == "away";
                    else if (words.Length == 3 && words[1] == "port") { if (words[2] is "open" or "shut" or "-") _doors[ip] = words[2]; }
                    else if (words.Length == 3 && words[1] == "game") _game[ip] = SteamGame.Unpacked(words[2]);
                    else Hear(from, words, true);
                }
                else if (words[0] == "OSF1")
                {
                    if (words.Length == 3 && words[1] is "ping" or "pong" && words[2] is "idle" or "hosting" or "playing") _state[ip] = words[2];
                    if (words[1] == "ping") Send(from, "pong " + Says(from.Address));
                }
                else if (words.Length == 4 && words[1] == "ack") { if (_sent.TryGetValue(words[2], out var sent) && sent.Ip.Equals(from.Address)) sent.Answer.TrySetResult(words[3]); }
                else if (words.Length == 5 && words[1] == "invite" && Regex.IsMatch(words[2], "^[0-9A-F]{16}\\z") && Friends.IsSecret(words[3])
                    && long.TryParse(words[4], NumberStyles.None, CultureInfo.InvariantCulture, out long until) && until < 253402300799)
                    Invited?.Invoke(new Received(from, words[2], words[3], DateTimeOffset.FromUnixTimeSeconds(until).UtcDateTime));
            }
        }

        void Hear(IPEndPoint from, string[] words, bool friend)
        {
            if (words.Length != 4 || !Regex.IsMatch(words[2], "^[0-9A-F]{16}\\z")) return;
            if (words[1] == "got") { if (_sent.TryGetValue(words[2], out var said) && said.Ip.Equals(from.Address)) said.Answer.TrySetResult(words[3]); return; }
            if (_sent.ContainsKey(words[2])) return;   // (this PC's own words, sent back by the router to its own address: a friend behind the same one)
            bool meet = words[1] is "add" or "in" or "plays" or "move" || friend && (words[1] is "key" or "who" or "know" or "meet");
            bool picture = friend && (Tennis.Word(words[1]) || words[1] is "kart" or "karthop" or "kartstate" or "kartcheck" or "karttag" or "pic" or "bit" or "ask" or "rep" or "knock" or "arena" or "room" or "vote1" or "keep" or "plan1" or "own" or "ses" or "bug" or "tv");
            if (!meet && !picture && !(friend && words[1] is "msg" or "call" or "yes" or "no" or "bye" or "typing")) return;
            string text;
            try { text = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(words[3])); } catch (Exception e) when (e is FormatException or ArgumentException) { return; }
            if (text.Length > 0 && (meet || picture || words[1] == "msg" || Regex.IsMatch(text, "^[0-9A-F]{16}\\z"))) Heard?.Invoke(new Word(from, words[1], words[2], text));
        }

        public void Dispose()
        {
            _closed = true;
            _udp.Dispose();
        }
    }
}
