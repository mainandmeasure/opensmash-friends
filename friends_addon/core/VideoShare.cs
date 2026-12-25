// SPDX-License-Identifier: GPL-3.0-or-later
// Moving pictures for the Arena TV, straight from one friend's PC to another: beside the voice of the same arena (LobbyVoice.cs),
// with the same friends, the same socket and the same secrets. Nothing goes out unless a friend there watches.
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenSmash.FriendsCore
{
    public enum VideoKind : byte { None, Match, Screen }

    /// <summary>one encoded picture (H.264, Annex B)</summary>
    public sealed record VideoFrame(byte[] Data, bool Key, uint Ms);

    public sealed class VideoShare : IDisposable
    {
        public const int PartMax = 1000, MostParts = 160, MostWatchers = 3, PacketMost = Header + Meta + Head + PartMax;
        const int Header = 32, Meta = 25, Head = 13, HelloSize = 11, Life = 4500, Waiting = 8, PendingMost = 320 << 10, QueueMost = 64 << 10;
        const byte IsHello = 1, IsPart = 2, IsSound = 3, IsBye = 4;
        static ReadOnlySpan<byte> Mark => "OSFT"u8;

        sealed class Peer
        {
            public string Name = "", Secret = "";
            public AesGcm Cipher = null!;
            public ulong Session, Last;
            public readonly ulong[] Seen = new ulong[16];   // (the last 1024 numbers: packets may come out of order, never twice)
            public long Heard, Told = -10000, KeyAt = -10000;
            // what they offer and watch
            public byte Offers;
            public bool Full;
            public VideoKind Wants;
            public bool NeedsKey = true;
            public int Queued;
            public uint Sent, SentThen, GotThen;   // (parts, for the loss they report)
            public int Lossy;
            // what comes from them
            public long RateAt;
            public int RateCount, RateBytes, Sounds;
        }
        sealed class Arrival { public byte[] Data = null!; public bool[] Has = null!; public int Count, Size; public bool Key; public uint Ms; public bool Whole => Count == Has.Length; }

        readonly object _gate = new();
        readonly Dictionary<IPEndPoint, Peer> _peers = new();
        readonly Action<IPEndPoint, byte[]> _send;
        readonly Func<long> _now;
        readonly ulong _session = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
        readonly AutoResetEvent _wake = new(false);
        readonly Thread? _thread;
        ulong _sequence;
        volatile bool _done;

        /// <summary>own: a thread of its own calls Tick (tests call it themselves)</summary>
        public VideoShare(Action<IPEndPoint, byte[]> send, bool own = true, Func<long>? now = null)
        {
            _send = send;
            _now = now ?? (() => Environment.TickCount64);
            if (!own) return;
            _thread = new Thread(() => { while (!_done) { bool busy; lock (_gate) busy = _queue.Count > 0; _wake.WaitOne(busy ? 8 : 250); Tick(); } }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena tv" };
            _thread.Start();
        }

        // ---- who is there

        /// <summary>the friends in this arena right now, each with the secret the voice has with them</summary>
        public void Refresh(Dictionary<IPEndPoint, string> friends, Func<IPEndPoint, string?> secret)
        {
            lock (_gate)
            {
                if (_done) return;
                foreach (var to in _peers.Keys.ToArray())
                    if (!friends.TryGetValue(to, out var name) || _peers[to].Name != name || secret(to) != _peers[to].Secret) Drop(to);
                foreach (var (to, name) in friends)
                    if (!_peers.ContainsKey(to) && secret(to) is { Length: > 0 } s)
                        _peers[to] = new Peer { Name = name, Secret = s, Cipher = new AesGcm(SHA256.HashData(Encoding.UTF8.GetBytes("OpenSmash Friends arena video 1|" + s)), 16) };
            }
        }

        void Drop(IPEndPoint to)
        {
            if (!_peers.Remove(to, out var p)) return;
            Unqueue(p);
            if (to.Equals(_from)) Forget();
            p.Cipher.Dispose();
        }

        bool Active(Peer p) => p.Heard != 0 && _now() - p.Heard < Life;
        static byte Bit(VideoKind kind) => kind switch { VideoKind.Match => 1, VideoKind.Screen => 2, _ => 0 };

        /// <summary>which friends have a picture to show. Full: enough others watch theirs already</summary>
        public List<(string Name, VideoKind Kind, bool Full)> Offers()
        {
            var all = new List<(string, VideoKind, bool)>();
            lock (_gate)
                foreach (var p in _peers.Values.Where(Active).OrderBy(p => p.Name, StringComparer.Ordinal))
                    foreach (var kind in new[] { VideoKind.Match, VideoKind.Screen })
                        if ((p.Offers & Bit(kind)) != 0) all.Add((p.Name, kind, p.Full));
            return all;
        }

        // ---- sending

        byte _offers;
        long _restUntil, _keyAsked = -10000, _overAt;
        int _over, _level;
        uint _number;
        sealed record Piece(Peer To, IPEndPoint At, byte[] Clear);
        readonly LinkedList<Piece> _queue = new();
        double _budget;
        long _budgetAt;

        static readonly int[] Rates = { 900_000, 550_000, 300_000 };
        /// <summary>what the encoder may use, bits a second: less for several watchers and after losses</summary>
        public int Rate { get { lock (_gate) return Math.Min(Rates[_level], 1_800_000 / Math.Max(1, _peers.Values.Count(p => p.Wants != VideoKind.None && Active(p)))); } }
        /// <summary>it stopped by itself, because the line did not carry it; it is offered again after a minute</summary>
        public bool Resting { get { lock (_gate) return _now() < _restUntil; } }
        /// <summary>a watcher needs a whole picture. Asked and answered by the encoder's thread; at most once a second</summary>
        public bool TakeKeyWanted()
        {
            lock (_gate)
            {
                if (_now() - _keyAsked < 1000 || !_peers.Values.Any(p => p.Wants != VideoKind.None && p.NeedsKey && Active(p))) return false;
                _keyAsked = _now();
                return true;
            }
        }

        public void Offer(VideoKind kind, bool on)
        {
            lock (_gate)
            {
                byte now = (byte)(on ? _offers | Bit(kind) : _offers & ~Bit(kind));
                if (now == _offers) return;
                _offers = now;
                if (!on) foreach (var p in _peers.Values) if (p.Wants == kind) { p.Wants = VideoKind.None; Unqueue(p); }
                foreach (var p in _peers.Values) p.Told = -10000;   // (said at once)
            }
            _wake.Set();
        }

        public int Watchers(VideoKind kind) { lock (_gate) return _now() < _restUntil ? 0 : _peers.Values.Count(p => p.Wants == kind && Active(p)); }
        public string[] WatcherNames(VideoKind kind) { lock (_gate) return _peers.Values.Where(p => p.Wants == kind && Active(p)).Select(p => p.Name).ToArray(); }

        public void Send(VideoKind kind, VideoFrame frame)
        {
            int parts = (frame.Data.Length + PartMax - 1) / PartMax;
            if (parts is 0 or > MostParts) return;
            lock (_gate)
            {
                if (_done || (_offers & Bit(kind)) == 0 || _now() < _restUntil) return;
                _number++;
                byte[][]? made = null;
                foreach (var (at, p) in _peers)
                {
                    if (p.Wants != kind || !Active(p) || p.NeedsKey && !frame.Key) continue;
                    if (p.Queued + frame.Data.Length > QueueMost + (frame.Key ? MostParts * PartMax : 0)) { Behind(p); if (_now() < _restUntil) return; continue; }
                    made ??= Enumerable.Range(0, parts).Select(i => Part(kind, frame, i, parts)).ToArray();
                    if (frame.Key) { p.NeedsKey = false; p.KeyAt = _now(); }
                    foreach (var one in made) { _queue.AddLast(new Piece(p, at, one)); p.Queued += one.Length; }
                }
            }
            _wake.Set();
        }

        byte[] Part(VideoKind kind, VideoFrame f, int i, int parts)
        {
            int size = Math.Min(PartMax, f.Data.Length - i * PartMax);
            var b = new byte[Head + size];
            b[0] = (byte)kind; b[1] = (byte)(f.Key ? 1 : 0);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2), _number);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6), f.Ms);
            b[10] = (byte)i; b[11] = (byte)parts;   // (b[12]: kept for later, 0)
            f.Data.AsSpan(i * PartMax, size).CopyTo(b.AsSpan(Head));
            return b;
        }

        // The line does not carry it: what waits for them is thrown away and they go on with the next whole picture. The third time
        // within ten seconds, or when even the smallest picture is too much, it stops: a match must never pay for the TV.
        void Behind(Peer p)
        {
            Unqueue(p);
            p.NeedsKey = true;
            if (_now() - _overAt > 10000) { _over = 0; _overAt = _now(); }
            if (++_over >= 3) Worse();
        }
        void Worse()
        {
            _over = 0;
            if (_level < Rates.Length - 1) { _level++; return; }
            _restUntil = _now() + 60000; _level = 1;
            _queue.Clear();
            foreach (var p in _peers.Values) { p.Queued = 0; p.Wants = VideoKind.None; p.NeedsKey = true; p.Told = -10000; }
        }
        void Unqueue(Peer p)
        {
            for (var n = _queue.First; n != null;) { var next = n.Next; if (n.Value.To == p) _queue.Remove(n); n = next; }
            p.Queued = 0;
        }

        /// <summary>The original screen-only packet, for callers without a picture clock</summary>
        public void SendSound(byte[] audio) => SendSound(VideoKind.Screen, audio);
        public void SendSound(VideoKind kind, byte[] audio)
        {
            if (!ValidSound(audio, kind)) return;
            lock (_gate)
            {
                if (_done || (_offers & Bit(kind)) == 0 || _now() < _restUntil) return;
                foreach (var (at, p) in _peers) if (p.Wants == kind && Active(p)) Write(at, p, IsSound, audio);
            }
        }

        /// <summary>says what is offered and watched, and lets the pictures out evenly, not in bursts that would delay the game's own packets</summary>
        public void Tick()
        {
            lock (_gate)
            {
                if (_done) return;
                long now = _now();
                foreach (var (at, p) in _peers)
                {
                    if (p.Wants != VideoKind.None && !Active(p)) { p.Wants = VideoKind.None; Unqueue(p); }
                    if (now - p.Told >= (at.Equals(_from) || p.Wants != VideoKind.None ? 1000 : 3000)) Hello(at, p);
                }
                if (_from != null) Next(now);
                double rate = Math.Min(3.0 * Rates[_level], 4_000_000) / 8000;   // (bytes a millisecond, for all watchers together)
                _budget = Math.Min(_budget + (now - _budgetAt) * rate, 12 * rate);
                _budgetAt = now;
                while (_budget > 0 && _queue.First is { } first)
                {
                    _queue.RemoveFirst();
                    var one = first.Value;
                    one.To.Queued -= one.Clear.Length;
                    one.To.Sent++;
                    _budget -= Header + Meta + one.Clear.Length;
                    Write(one.At, one.To, IsPart, one.Clear);
                }
            }
        }

        void Hello(IPEndPoint to, Peer p)
        {
            p.Told = _now();
            Span<byte> b = stackalloc byte[HelloSize];
            b.Clear();
            bool full = p.Wants == VideoKind.None && _peers.Values.Count(q => q.Wants != VideoKind.None && Active(q)) >= MostWatchers;
            b[0] = (byte)((_now() < _restUntil ? 0 : _offers) | (full ? 128 : 0));
            if (to.Equals(_from)) { b[1] = (byte)_kind; b[2] = (byte)(_needKey ? 1 : 0); BinaryPrimitives.WriteUInt32LittleEndian(b[3..], _gotParts); }
            Write(to, p, IsHello, b);
        }

        void Write(IPEndPoint to, Peer p, byte what, ReadOnlySpan<byte> body)
        {
            Span<byte> clear = stackalloc byte[Meta + body.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(clear, _session);
            BinaryPrimitives.WriteUInt64LittleEndian(clear[8..], p.Session);
            BinaryPrimitives.WriteUInt64LittleEndian(clear[16..], ++_sequence);
            clear[24] = what;
            body.CopyTo(clear[Meta..]);
            var packet = new byte[Header + clear.Length];
            Mark.CopyTo(packet);
            RandomNumberGenerator.Fill(packet.AsSpan(4, 12));
            p.Cipher.Encrypt(packet.AsSpan(4, 12), clear, packet.AsSpan(Header), packet.AsSpan(16, 16), Mark);
            _send(to, packet);
        }

        // ---- watching

        IPEndPoint? _from;
        VideoKind _kind;
        bool _needKey;
        uint _last, _gotParts;
        long _stuck;
        readonly Dictionary<uint, Arrival> _coming = new();
        int _pending;
        /// <summary>a picture of the friend this player watches, in order. On the network's thread: only put it away there</summary>
        public Action<VideoFrame>? Picture;
        public Action<byte[]>? Sound;
        static bool ValidSound(ReadOnlySpan<byte> p, VideoKind kind) => VideoSound.Fine(p, kind) ||
            kind == VideoKind.Screen && p.Length == VoiceCodec.PacketMax && p[4] <= 88;

        public (string Name, VideoKind Kind) Watched { get { lock (_gate) return _from != null && _peers.TryGetValue(_from, out var p) ? (p.Name, _kind) : ("", VideoKind.None); } }

        /// <summary>false: they show nothing of that kind now. An empty name ends it</summary>
        public bool Watch(string friend, VideoKind kind)
        {
            lock (_gate)
            {
                var (at, p) = _peers.FirstOrDefault(x => x.Value.Name == friend && Active(x.Value) && !x.Value.Full && kind != VideoKind.None && (x.Value.Offers & Bit(kind)) != 0);
                if (at != null && at.Equals(_from) && _kind == kind) return true;
                var before = _from;
                Forget();
                if (before != null && _peers.TryGetValue(before, out var old)) Hello(before, old);   // (they stop at once)
                if (at == null || _done) return false;
                (_from, _kind, _needKey, _gotParts) = (at, kind, true, 0);
                Hello(at, p);
                return true;
            }
        }
        void Forget() { _from = null; _kind = VideoKind.None; _coming.Clear(); _pending = 0; _last = 0; _stuck = 0; _needKey = false; }

        public void Receive(IPEndPoint from, byte[] packet)
        {
            int n = packet.Length - Header - Meta;
            if (n < 0 || packet.Length > PacketMost || !packet.AsSpan().StartsWith(Mark)) return;
            lock (_gate)
            {
                if (_done || !_peers.TryGetValue(from, out var p)) return;
                long now = _now();
                // (a rate no honest PC comes near: about 4 Mbit/s. Counted before the work of opening it)
                if (now - p.RateAt >= 1000) { p.RateAt = now; p.RateCount = p.RateBytes = p.Sounds = 0; }
                if (++p.RateCount > 700 || (p.RateBytes += packet.Length) > 600_000) return;
                Span<byte> clear = stackalloc byte[Meta + n];
                try { p.Cipher.Decrypt(packet.AsSpan(4, 12), packet.AsSpan(Header), packet.AsSpan(16, 16), clear, Mark); }
                catch (CryptographicException) { return; }
                ulong session = BinaryPrimitives.ReadUInt64LittleEndian(clear), echo = BinaryPrimitives.ReadUInt64LittleEndian(clear[8..]), seq = BinaryPrimitives.ReadUInt64LittleEndian(clear[16..]);
                byte what = clear[24];
                var body = clear[Meta..];
                if (session == 0 || session == _session) return;
                if (session != p.Session)
                {
                    if (what != IsHello || n != HelloSize || echo != _session && Active(p)) return;
                    p.Session = session; p.Last = 0; Array.Clear(p.Seen); p.Heard = 0; p.Offers = 0; p.Wants = VideoKind.None; p.NeedsKey = true; Unqueue(p);
                    if (from.Equals(_from)) { _coming.Clear(); _pending = 0; _last = 0; _needKey = true; }
                    if (now - p.Told > 200) Hello(from, p);   // (they learn this session at once)
                }
                if (echo != _session || !Fresh(p, seq)) return;
                if (what == IsHello && n == HelloSize) Said(from, p, body, now);
                else if (!Active(p)) return;
                else if (what == IsBye && n == 0) { p.Heard = 0; p.Offers = 0; p.Wants = VideoKind.None; Unqueue(p); if (from.Equals(_from)) Forget(); }
                else if (!from.Equals(_from)) return;   // (pictures only from whom this player watches)
                else if (what == IsPart && n > Head) Take(body, now);
                else if (what == IsSound && ++p.Sounds <= 60 && ValidSound(body, _kind)) Sound?.Invoke(body.ToArray());
            }
        }

        static bool Fresh(Peer p, ulong seq)
        {
            const ulong window = 1024;
            if (seq == 0 || seq + window <= p.Last) return false;
            if (seq > p.Last)
            {
                if (seq - p.Last >= window) Array.Clear(p.Seen);
                else for (ulong i = p.Last + 1; i < seq; i++) p.Seen[i % window / 64] &= ~(1UL << (int)(i % 64));
                p.Last = seq;
            }
            else if ((p.Seen[seq % window / 64] & 1UL << (int)(seq % 64)) != 0) return false;
            p.Seen[seq % window / 64] |= 1UL << (int)(seq % 64);
            return true;
        }

        void Said(IPEndPoint from, Peer p, ReadOnlySpan<byte> b, long now)
        {
            bool first = !Active(p);
            p.Heard = now;
            p.Offers = (byte)(b[0] & 3); p.Full = (b[0] & 128) != 0;
            if (from.Equals(_from) && ((p.Offers & Bit(_kind)) == 0 || p.Full)) Forget();
            var wants = b[1] is 1 or 2 && (_offers & b[1]) != 0 && now >= _restUntil ? (VideoKind)b[1] : VideoKind.None;   // (Bit(kind) is the kind's own number)
            uint got = BinaryPrimitives.ReadUInt32LittleEndian(b[3..]);
            if (wants != p.Wants)
            {
                if (wants != VideoKind.None && p.Wants == VideoKind.None && _peers.Values.Count(q => q != p && q.Wants != VideoKind.None && Active(q)) >= MostWatchers) { if (now - p.Told > 200) Hello(from, p); return; }
                Unqueue(p);
                (p.Wants, p.NeedsKey, p.Sent, p.SentThen, p.GotThen, p.Lossy) = (wants, true, 0, 0, 0, 0);
            }
            else if (wants != VideoKind.None)
            {
                if (b[2] != 0 && now - p.KeyAt > 700) p.NeedsKey = true;   // (sooner: said before the last one arrived)
                // (what is still on its way is not lost: a tenth, and 40 parts)
                uint sent = p.Sent - p.SentThen;
                if (sent >= 200)
                {
                    long came = (long)got - p.GotThen;
                    p.Lossy = came >= 0 && came < sent * 0.9 - 40 ? p.Lossy + 1 : 0;
                    (p.SentThen, p.GotThen) = (p.Sent, got);
                    if (p.Lossy >= 2) { p.Lossy = 0; Worse(); }
                }
            }
            if (first && now - p.Told > 200) Hello(from, p);
        }

        void Take(ReadOnlySpan<byte> b, long now)
        {
            uint number = BinaryPrimitives.ReadUInt32LittleEndian(b[2..]), ms = BinaryPrimitives.ReadUInt32LittleEndian(b[6..]);
            int i = b[10], parts = b[11], size = b.Length - Head;
            bool key = b[1] == 1;
            if (b[0] != (byte)_kind || b[1] > 1 || b[12] != 0 || parts is 0 or > MostParts || i >= parts || (i < parts - 1 ? size != PartMax : size > PartMax)) return;
            _gotParts++;
            if (number <= _last || _needKey && !key && !_coming.Any(c => c.Value.Key && c.Key < number) || !key && number - _last > 2 * Waiting) { if (!key && number > _last) Ask(now); return; }
            if (!_coming.TryGetValue(number, out var a))
            {
                if (_coming.Count >= Waiting || _pending + parts * PartMax > PendingMost)
                {   // (too much is unfinished: a newer whole picture takes its place, anything else is lost)
                    if (!key) { Lost(now); return; }
                    _coming.Clear(); _pending = 0;
                }
                _coming[number] = a = new Arrival { Data = new byte[parts * PartMax], Has = new bool[parts], Key = key, Ms = ms };
                _pending += a.Data.Length;
            }
            if (a.Has.Length != parts || a.Key != key || a.Ms != ms || a.Has[i]) return;
            b[Head..].CopyTo(a.Data.AsSpan(i * PartMax));
            a.Has[i] = true; a.Count++; a.Size += size;
            Next(now);
        }

        // Hands on what is whole, in order. A gap waits a quarter of a second for a late packet; then the next whole picture is needed.
        void Next(long now)
        {
            while (_coming.Count > 0)
            {
                uint next = _needKey || !_coming.ContainsKey(_last + 1) ? _coming.Where(c => c.Value is { Key: true, Whole: true }).Select(c => c.Key).DefaultIfEmpty().Max() : _last + 1;
                if (next != 0 && _coming[next].Whole)
                {
                    var a = _coming[next];
                    (_last, _stuck) = (next, 0);
                    if (a.Key) _needKey = false;
                    foreach (uint old in _coming.Keys.Where(k => k <= next).ToArray()) { _pending -= _coming[old].Data.Length; _coming.Remove(old); }
                    Picture?.Invoke(new VideoFrame(a.Data.AsSpan(0, a.Size).ToArray(), a.Key, a.Ms));
                    continue;
                }
                if (_needKey) { Ask(now); return; }
                if (_stuck == 0) _stuck = now;
                else if (now - _stuck > 250) Lost(now);
                return;
            }
            if (_needKey) Ask(now);
        }
        void Lost(long now)
        {
            _needKey = true; _stuck = 0;
            foreach (uint k in _coming.Where(c => !c.Value.Key).Select(c => c.Key).ToArray()) { _pending -= _coming[k].Data.Length; _coming.Remove(k); }
            Ask(now);
        }
        void Ask(long now) { _needKey = true; if (_from != null && _peers.TryGetValue(_from, out var p) && now - p.Told > 400) Hello(_from, p); }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_done) return;
                foreach (var (at, p) in _peers) if (Active(p)) Write(at, p, IsBye, default);
                _done = true;
                _queue.Clear();
                foreach (var to in _peers.Keys.ToArray()) Drop(to);
            }
            _wake.Set();
        }
    }

    /// <summary>the last seconds of a match, encoded: for Instant Replay and a saved clip. It always begins with a whole picture</summary>
    public sealed class VideoTail
    {
        public const int Seconds = 15, Most = 4 << 20;
        readonly LinkedList<VideoFrame> _frames = new();
        int _size;
        public int Size { get { lock (_frames) return _size; } }

        public void Add(VideoFrame f)
        {
            lock (_frames)
            {
                if (_frames.Last is { } last && f.Ms < last.Value.Ms) Clear();   // (another stream)
                if (_frames.Count == 0 && !f.Key) return;
                _frames.AddLast(f); _size += f.Data.Length;
                while (_frames.Count > 0)
                {
                    var next = _frames.First!.Next;
                    while (next is { Value.Key: false }) next = next.Next;
                    bool big = _size > Most;
                    if (!big && (next == null || f.Ms - next.Value.Ms < Seconds * 1000)) return;
                    while (_frames.First is { } first && first != next) { _size -= first.Value.Data.Length; _frames.RemoveFirst(); }
                }
            }
        }
        public void Clear() { lock (_frames) { _frames.Clear(); _size = 0; } }
        public VideoFrame[] Copy() { lock (_frames) return _frames.ToArray(); }
    }

    /// <summary>what another PC sent is looked at before Windows' decoder sees it: only plain pictures, none larger than the TV's</summary>
    public static class VideoGuard
    {
        public const int Wide = 640, High = 360;

        public static bool Fine(VideoFrame f)
        {
            var d = f.Data;
            bool sizes = false, picture = false;
            int at = Start(d, 0);
            if (at != 0) return false;
            while (at >= 0)
            {
                int from = at + (d[at + 2] == 1 ? 3 : 4), next = Start(d, from);
                if (from >= d.Length) return false;
                int end = next < 0 ? d.Length : next;
                if ((d[from] & 0x80) != 0) return false;
                switch (d[from] & 31)
                {
                    case 7: if (Size(d.AsSpan(from + 1, end - from - 1)) is not (> 0 and <= Wide, > 0 and <= High)) return false; sizes = true; break;
                    case 5: if (!f.Key || !sizes) return false; picture = true; break;
                    case 1: picture = true; break;
                    case 6 or 8 or 9 or 12: break;   // (notes, settings of the picture, borders, filling)
                    default: return false;
                }
                at = next;
            }
            return picture && (!f.Key || sizes);
        }

        /// <summary>where the next piece's start code begins, -1: none</summary>
        public static int Start(byte[] d, int from)
        {
            for (int i = from; i + 3 <= d.Length; i++)
                if (d[i] == 0 && d[i + 1] == 0 && (d[i + 2] == 1 || i + 4 <= d.Length && d[i + 2] == 0 && d[i + 3] == 1)) return i;
            return -1;
        }

        /// <summary>the picture's size by the sequence's settings (H.264, 7.3.2.1.1); (0, 0): not to be read, or not of the plain kind</summary>
        public static (int Wide, int High) Size(ReadOnlySpan<byte> sps)
        {
            if (sps.Length is < 4 or > 256) return (0, 0);
            var clean = new byte[sps.Length]; int n = 0, zeros = 0;
            foreach (byte b in sps) { if (zeros >= 2 && b == 3) { zeros = 0; continue; } zeros = b == 0 ? zeros + 1 : 0; clean[n++] = b; }
            int bit = 24; bool bad = false;
            uint Bit() { if (bit >= n * 8) { bad = true; return 0; } uint v = (uint)(clean[bit / 8] >> 7 - bit % 8 & 1); bit++; return v; }
            uint Ue() { int z = 0; while (!bad && Bit() == 0) if (++z > 20) { bad = true; return 0; } uint v = 1; for (int i = 0; i < z; i++) v = v << 1 | Bit(); return v - 1; }
            int profile = clean[0];
            if (profile is not (66 or 77 or 88 or 100)) return (0, 0);
            Ue();
            if (profile == 100) { if (Ue() != 1 || Ue() != 0 || Ue() != 0) return (0, 0); Bit(); if (Bit() != 0) return (0, 0); }   // (4:2:0, 8 bits, no lists of its own)
            Ue();
            uint order = Ue();
            if (order == 0) Ue(); else if (order == 1) return (0, 0);
            if (Ue() > 16) return (0, 0);
            Bit();
            long w = (Ue() + 1L) * 16, h = (Ue() + 1L) * 16;
            if (Bit() != 1) return (0, 0);   // (no half pictures)
            Bit();
            if (Bit() == 1) { long l = Ue(), r = Ue(), t = Ue(), b = Ue(); w -= 2 * (l + r); h -= 2 * (t + b); }
            return bad || w is <= 0 or > 4096 || h is <= 0 or > 4096 ? (0, 0) : ((int)w, (int)h);
        }
    }

    public sealed partial class Engine
    {
        /// <summary>there as long as voice chat is, with the same friends: who leaves voice chat shows and sees nothing</summary>
        public VideoShare? Video { get; private set; }
        public void SetShareMatch(bool on) { if (Data.ShareMatch == on) return; Data.ShareMatch = on; Save(); }
        void VideoOn() => _presence!.Video = Video = new VideoShare(_presence.SendGroup);
        void VideoPulse(Dictionary<IPEndPoint, string> friends, Dictionary<IPEndPoint, string>? secrets) => Video?.Refresh(friends, to => secrets == null ? _voiceRoom : secrets.GetValueOrDefault(to));
        void VideoOff() { if (_presence != null) _presence.Video = null; Video?.Dispose(); Video = null; }
    }
}
