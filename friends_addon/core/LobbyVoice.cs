// SPDX-License-Identifier: GPL-3.0-or-later
// Voice with the friends in the same private lobby or Battle Arena. On by default unless the player opts out. No addresses are relayed and no voice is forwarded.
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace OpenSmash.FriendsCore
{
    public sealed partial class LobbyVoice : IDisposable
    {
        sealed class Peer
        {
            public string Name = "";
            public ulong Session, Last;
            public long Heard, Alive = Environment.TickCount64;   // (Alive: when it was last there, or first expected)
            public bool Met;
            public int Slot = -1, Percent = 100, LastSlot = -1;
            public Clip? Sound;
            public VoiceQueue Audio = new();
            public VoiceTune.Balance Balance = new();
            public VoiceFx Fx = new();
            public string Secret = "";
            public AesGcm Cipher = null!;
        }

        readonly object _gate = new();
        readonly Dictionary<IPEndPoint, Peer> _peers = new();
        readonly Action<IPEndPoint,byte[]> _send;
        readonly AesGcm? _cipher;   // (null: each pair in an arena has its own)
        readonly ulong _session = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
        ulong _sequence;
        bool _done;
        public volatile Near.Scene Scene = Near.Scene.None;
        public volatile bool Muted;
        // Only the receiver's mix can use this perspective. Never advertise another fighter as our own.
        public volatile int ListenSlot = -1;
        const int Header = 32, Meta = 25, Life = 4500;
        public LobbyVoice(string room, Action<IPEndPoint,byte[]> send)
        {
            if (!Friends.IsSecret(room)) throw new ArgumentException("Lobby voice requires a private invite.");
            _send = send;
            _cipher = new AesGcm(SHA256.HashData(Encoding.UTF8.GetBytes("OpenSmash Friends lobby voice 1|" + room)), 16);
        }

        static AesGcm Lock(string secret) => new(SHA256.HashData(Encoding.UTF8.GetBytes("OpenSmash Friends arena voice 1|" + secret)), 16);
        /// <summary>in a Battle Arena: Refresh says each pair's own secret</summary>
        public LobbyVoice(Action<IPEndPoint,byte[]> send) => _send = send;

        /// <summary>jokes with the voices heard here (VoiceFx)</summary>
        /// <summary>the friends this player does not want to hear, by name: until the app ends</summary>
        public volatile IReadOnlyCollection<string> Silent = Array.Empty<string>();
        public volatile int Funny = VoiceFx.Some, Volume = 100;   // (Volume: percent, the game's own setting in Mario Kart)

        static bool Active(Peer p) => p.Heard != 0 && Environment.TickCount64 - p.Heard < Life;
        public void Speakers(List<(string Name, int Level, int Slot)> rows)
        {
            lock (_gate) foreach (var p in _peers.Values)
                if (Active(p) && !Scene.Muted(p.Slot) && !Silent.Contains(p.Name) && p.Audio.Speaking is > 0 and var level) rows.Add((p.Name, level, p.Slot));
        }
        /// <summary>which fighter each friend here is, as their own game says it</summary>
        public Dictionary<int, string> SlotNames() { var all = new Dictionary<int, string>(); lock (_gate) foreach (var p in _peers.Values) if (Active(p) && p.Slot >= 0) all[p.Slot] = p.Name; return all; }
        public string Names { get { lock (_gate) return string.Join(", ", _peers.Values.Where(Active).Select(p => p.Name).OrderBy(s => s)); } }

        /// <summary>who was here and says nothing any more, and who never came: their PC is gone, or no way leads there</summary>
        public List<(IPEndPoint To, bool Met)> Gone(int met = 10000, int never = 20000)
        {
            long now = Environment.TickCount64;
            lock (_gate) return _peers.Where(p => now - p.Value.Alive > (p.Value.Met ? met : never)).Select(p => (p.Key, p.Value.Met)).ToList();
        }

        public void Refresh(Dictionary<IPEndPoint,string> friends, bool announce, Dictionary<IPEndPoint,string>? secrets = null)
        {
            lock (_gate)
            {
                if (_done) return;
                foreach (var to in _peers.Keys.ToArray())
                    if (!friends.TryGetValue(to, out var name) || _peers[to].Name != name || _cipher == null && secrets?.GetValueOrDefault(to) != _peers[to].Secret) Drop(to);
                foreach (var f in friends)
                {
                    if (!_peers.TryGetValue(f.Key, out var p))
                    {
                        string secret = secrets?.GetValueOrDefault(f.Key) ?? "";
                        if (_cipher == null && secret.Length == 0) continue;
                        _peers[f.Key] = p = new Peer { Name = f.Value, Secret = secret, Cipher = _cipher ?? Lock(secret) };
                    }
                    if (p.Heard != 0 && !Active(p)) { p.Heard = 0; p.Audio = new(); p.Slot = -1; }
                    if (announce) Write(f.Key, p, Array.Empty<byte>());
                }
            }
        }

        void Drop(IPEndPoint to) { if (_peers.Remove(to, out var p) && p.Cipher != _cipher) p.Cipher.Dispose(); }

        // Heartbeats exchange fresh session IDs. Only a peer that echoed this join can receive sound.
        void Write(IPEndPoint to, Peer p, byte[] audio)
        {
            Span<byte> clear = stackalloc byte[Meta + audio.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(clear, _session);
            BinaryPrimitives.WriteUInt64LittleEndian(clear[8..], p.Session);
            BinaryPrimitives.WriteUInt64LittleEndian(clear[16..], ++_sequence);
            clear[24] = (byte)(Scene.Local + 1);
            audio.CopyTo(clear[Meta..]);
            byte[] packet = new byte[Header + clear.Length];
            "OSFG"u8.CopyTo(packet);
            RandomNumberGenerator.Fill(packet.AsSpan(4,12));
            p.Cipher.Encrypt(packet.AsSpan(4,12), clear, packet.AsSpan(Header), packet.AsSpan(16,16), "OSFG"u8);
            _send(to, packet);
        }

        public void Receive(IPEndPoint from, byte[] packet)
        {
            int n = packet.Length - Header - Meta;
            if (n is not (0 or 1 or 2 or VoiceCodec.PacketMax or BoardSize) || !packet.AsSpan().StartsWith("OSFG"u8)) return;
            lock (_gate)
            {
                if (_done || !_peers.TryGetValue(from, out var p)) return;
                if (n == BoardSize && (!Ready(Environment.TickCount64) || !Hears(p) || Silent.Contains(p.Name))) return;
                Span<byte> clear = stackalloc byte[Meta + n];
                try { p.Cipher.Decrypt(packet.AsSpan(4,12), packet.AsSpan(Header), packet.AsSpan(16,16), clear, "OSFG"u8); }
                catch (CryptographicException) { return; }
                ulong session = BinaryPrimitives.ReadUInt64LittleEndian(clear);
                ulong echo = BinaryPrimitives.ReadUInt64LittleEndian(clear[8..]);
                ulong seq = BinaryPrimitives.ReadUInt64LittleEndian(clear[16..]);
                if (session == 0 || session == _session || clear[24] > 8) return;
                if (session != p.Session)
                {
                    if (n != 0 || (echo != _session && Active(p))) return;
                    p.Session = session; p.Last = 0; p.Heard = 0; p.Audio = new();
                }
                if (echo != _session || seq <= p.Last) return;
                p.Last = seq;
                if (n == 1) { p.Heard = 0; p.Audio = new(); p.Slot = -1; return; }
                if (n == 0 && !Active(p) && _peers.Values.Count(Active) >= 7) return;
                if (n > 0 && !Active(p)) return;
                if (n == BoardSize) { ReadClip(p, clear[Meta..]); return; }
                p.Heard = p.Alive = Environment.TickCount64;
                p.Met = true;
                p.Slot = clear[24] - 1;
                if (p.Slot >= 0) p.LastSlot = p.Slot;
                if (n > 0 && VoiceCodec.Unpack(clear[Meta..].ToArray(), out var number, out var pcm) && pcm != null)
                    p.Audio.Put(number, pcm);
            }
        }

        public void Send(byte[] audio)
        {
            lock (_gate)
            {
                var scene = Scene;
                if (_done || Muted || scene.Muted(scene.Local) || audio.Length != VoiceCodec.PacketMax) return;
                foreach (var pair in _peers) if (Active(pair.Value)) Write(pair.Key, pair.Value, audio);
            }
        }

        public void Mix(int[] mix, Near.Scene scene)
        {
            lock (_gate)
            {
                if (_done) return;
                long now = Environment.TickCount64;
                bool board = Ready(now) && scene.Present == 0;
                if (board) MixClip(_own, mix, Volume);
                int listen = ListenSlot;
                var ears = scene.Local < 0 && scene.Spatial && scene.Has(listen) && !scene.Muted(listen)
                    ? scene with { Local = listen } : scene;
                foreach (var p in _peers.Values)
                {
                    if (!Active(p)) continue;
                    if (board && p.Sound != null && Hears(p) && !Silent.Contains(p.Name)) MixClip(p.Sound, mix, p.Percent);
                    int slot = p.Slot;
                    bool sure = slot >= 0 && slot != scene.Local && !_peers.Values.Any(q => q != p && Active(q) && q.Slot == slot);
                    p.Fx.Look(scene, sure ? slot : -1, Funny, now);
                    if (p.Audio.Take() is not { } pcm) continue;
                    // An ambiguous position can center a voice, but never restore speech from a silent slot.
                    if (scene.Muted(slot) || Silent.Contains(p.Name)) continue;
                    if (!sure) slot = -1;
                    p.Audio.Measure(pcm);
                    p.Fx.Apply(pcm);
                    var (gain, pan) = ears.Mix(slot);
                    p.Balance.Add(pcm, mix, gain * Volume / 100 * p.Percent / 100, pan);
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_done) return;
                _done = true;
                foreach (var pair in _peers) if (Active(pair.Value)) Write(pair.Key, pair.Value, new byte[1]);
                foreach (var to in _peers.Keys.ToArray()) Drop(to);
                _cipher?.Dispose();
            }
        }
    }

    public sealed partial class Engine
    {
        public LobbyVoice? Group { get; private set; }
        volatile IReadOnlyCollection<string> _silent = Array.Empty<string>();
        public IReadOnlyCollection<string> Silent => _silent;
        /// <summary>that friend is not heard in voice chat, or is again. They are not told, and hear this player as before</summary>
        public void Silence(string friend, bool silent)
        {
            _silent = silent ? _silent.Append(friend).Distinct().ToArray() : _silent.Where(n => n != friend).ToArray();
            if (Group is { } g) g.Silent = _silent;
        }
        string _voiceRoom = "", _voiceId = "", _voiceNames = "";
        long _pulse, _voiceAgain;
        // The Battle Arena this PC's game is in: its mark (nobody learns the arena itself from it) and this PC's half of each
        // pair's secret. Friends who play are told both, and say theirs.
        string _arena = "", _arenaKey = "";
        readonly Dictionary<string, (string Mark, string Key, DateTime At)> _arenas = new();   // by address
        readonly Dictionary<string, DateTime> _arenaTold = new();
        readonly Dictionary<string, long> _arenaQuiet = new();   // by address: not counted as there until it says so again, after this moment
        readonly Near _doorway = new();
        /// <summary>(tests: which arena a game is in)</summary>
        public Func<int, uint>? ArenaOf { get; set; }
        public bool ArenaVoice(int game) => Group != null && _game is { HasExited: false } current && current.Id == game &&
            (_inArena || _private && _ours?.Pid == game && Friends.Arena(_voiceRoom));

        bool _inArena;   // the running voice is an arena's, or a race's

        /// <summary>Mario Kart is in a matchmade lobby (and no Smash runs): friends in the same one talk as in an arena</summary>
        bool Racing => _raceMe.Length > 0 && _kart.Running && _game is not { HasExited: false };
        bool Underway => _game is { HasExited: false } || Racing;
        /// <summary>that friend's PC says it plays: Smash by its own word, Mario Kart by Kart's</summary>
        bool PlaysToo(Presence line, Friend f, IPEndPoint to) => Racing ? _kart.State(f.Code).Plays : line.StateOf(to.Address) is "hosting" or "playing";

        void SetVoiceRoom(string room)
        {
            _voiceRoom = Friends.IsSecret(room) ? room : "";
            _voiceId = _voiceRoom.Length == 0 ? "" : Guid.NewGuid().ToString("N");
        }

        public void VoicePulse(bool immediate = false)
        {
            if (_disposed) return;
            if (Environment.TickCount64 >= _roomsNext) { _roomsNext = Environment.TickCount64 + 1000; WatchRooms(); }
            if (Group == null) TurnOnVoice();
            if (Group is not { } group) return;
            if (_presence == null || !Data.Online || !(_inArena ? _arena.Length > 0 : _private && _ours != null) || !Underway)
            { LeaveVoice(); Changed(); return; }
            bool pulse = Environment.TickCount64 >= _pulse;
            if (!pulse && !immediate) return;
            if (pulse) _pulse = Environment.TickCount64 + 1000;
            if (_inArena) { LookAtArena(); if (Group != group) return; }
            group.Funny = VoiceTune.Read(Data.VoiceTune).Funny;
            group.Volume = Racing ? _kart.Current?.Volume ?? 100 : 100;
            var peers = new Dictionary<IPEndPoint,string>();
            var secrets = _inArena ? new Dictionary<IPEndPoint,string>() : null;
            if (_inArena) foreach (var (to, met) in group.Gone()) _arenaQuiet[to.Address.ToString()] = Environment.TickCount64 + (met ? 0 : 60000);   // (the microphone does not wait for a PC that vanished)
            foreach (var f in Data.List)
                if (f.By.Length == 0 && f.Seen != null && !Data.IsBlocked(f.Name) && f.Code.Length > 0 &&
                    !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) is { } to &&
                    PlaysToo(_presence, f, to) && (secrets == null || Together(to, secrets))) peers.TryAdd(to, f.Name);
            if (secrets != null && peers.Count == 0) { LeaveVoice(); Changed(); return; }   // (nobody of theirs is in the arena any more: the microphone closes)
            group.Refresh(peers, pulse, secrets);
            VideoPulse(peers, secrets);
            string names = group.Names;
            if (_voiceNames != names) { _voiceNames = names; Changed(); }
        }

        // Once the player has turned voice on it comes on by itself, in every lobby and arena with friends.
        void TurnOnVoice()
        {
            if (!Data.AutoVoice || _presence == null || !Data.Online || _starting || Talk.State != CallState.None || Talk.Closed || !Underway) return;
            if (!Racing && _private && _ours != null) { if (_voiceId.Length > 0 && Environment.TickCount64 >= _voiceAgain) StartVoice(false); return; }
            LookAtArena();
            if (_arena.Length == 0 || Environment.TickCount64 < _voiceAgain) return;
            var secrets = new Dictionary<IPEndPoint,string>();
            if (Data.List.Any(f => f.By.Length == 0 && f.Seen != null && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) is { } to && Together(to, secrets))) StartVoice(true);
        }

        bool StartVoice(bool arena)
        {
            var voice = arena ? new LobbyVoice(_presence!.SendGroup) : new LobbyVoice(_voiceRoom, _presence!.SendGroup);
            voice.Muted = Data.LobbyMuted;
            voice.Silent = _silent;
            _presence.Group = Group = voice;
            VideoOn();
            _inArena = arena;
            if (_voiceId.Length == 0) _voiceId = Guid.NewGuid().ToString("N");   // (MUTE names the voice it was drawn for)
            Talk.GroupActive = true; _pulse = 0;
            if (_shell.OpenSound(voice.Send) == null)
            {
                LeaveVoice();
                _voiceAgain = Environment.TickCount64 + 60000;
                Message = "Voice chat: no microphone or speakers were found. MICROPHONE + SPEAKERS chooses them.";
                return false;
            }
            _shell.VoiceOn(arena);
            return true;
        }

        void LookAtArena()
        {
            uint now = !Data.AutoVoice || _private || _game is not { HasExited: false } ? 0 : _room;
            string mark = Racing && Data.AutoVoice ? _raceMe : now == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("OpenSmash Friends arena 1|" + GameStart.Setting(_root, "online_server.txt") + "|" + now)))[..16];
            if (mark != _arena)
            {
                if (_inArena) LeaveVoice();
                _arena = mark;
                if (mark.Length == 0 && _presence is { } still)
                    foreach (string told in _arenaTold.Keys.ToList())   // (who was told that this player is there hears that they left)
                        if (IPEndPoint.TryParse(told, out var to)) _ = still.TellAsync(to, "arena", "-", () => _arena.Length == 0 && Talk_(to), 3);
                _arenaKey = mark.Length == 0 ? "" : Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                _arenaTold.Clear();
            }
            if (_arena.Length == 0 || _presence is not { } line) return;
            foreach (var f in Data.List)
                if (f.By.Length == 0 && f.Seen != null && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) is { } to
                    && PlaysToo(line, f, to) && !(_arenaTold.TryGetValue(to.ToString(), out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(40)))
                {
                    _arenaTold[to.ToString()] = DateTime.UtcNow;
                    string mine = _arena;
                    _ = line.TellAsync(to, "arena", _arena + "|" + _arenaKey, () => _arena == mine && Talk_(to), 3);
                }
        }
        bool Talk_(IPEndPoint to) => Data.List.Any(f => f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) && to.Equals(AddressOf(f.Code, _port)));

        // a friend's PC says which arena it is in
        void Arena(Presence.Word w)
        {
            if (w.Text == "-") { _presence?.Answer(w, "ok"); if (_arenas.Remove(w.From.Address.ToString())) VoicePulse(true); return; }
            var parts = w.Text.Split('|');
            if (parts.Length != 2 || parts[0].Length != 16 || parts[1].Length != 32 || !w.Text.All(c => c is '|' or >= '0' and <= '9' or >= 'A' and <= 'F')) return;
            string ip = w.From.Address.ToString();
            if (_arenas.Count > 200) _arenas.Clear();
            bool news = !_arenas.TryGetValue(ip, out var was) || was.Mark != parts[0] || was.Key != parts[1];
            _arenas[ip] = (parts[0], parts[1], DateTime.UtcNow);
            _presence?.Answer(w, "ok");
            if (_arenaQuiet.TryGetValue(ip, out long quiet) && (news || Environment.TickCount64 >= quiet)) news = _arenaQuiet.Remove(ip);
            if (news) VoicePulse(true);
        }

        bool Together(IPEndPoint to, Dictionary<IPEndPoint,string> secrets)
        {
            if (_arenaQuiet.ContainsKey(to.Address.ToString())) return false;
            if (_arena.Length == 0 || !_arenas.TryGetValue(to.Address.ToString(), out var they) || DateTime.UtcNow - they.At > TimeSpan.FromSeconds(100) || Elsewhere(to)) return false;
            // (the mark holds the text of the server setting, which two PCs can write differently: the same arena on the same server is as good)
            if (Racing) { if (_kart.Current?.Shares(they.Mark) != true) return false; }
            else if (they.Mark != _arena && !(Here is { Arena: not 0 } here && Data.List.Any(f => f.By.Length == 0 && f.Code.Length > 0 && to.Equals(AddressOf(f.Code, _port)) && There(f.Code) == here))) return false;
            string mark = string.CompareOrdinal(_arena, they.Mark) < 0 ? _arena : they.Mark;
            bool first = string.CompareOrdinal(_arenaKey, they.Key) < 0;
            secrets[to] = mark + "|" + (first ? _arenaKey + they.Key : they.Key + _arenaKey);
            return true;
        }

        void SwitchVoice(bool on)
        {
            Data.AutoVoice = on; Data.VoiceSet = true; Save();
            _voiceAgain = 0;
            if (!on) { LeaveVoice(); Message = "Voice chat is off: your microphone stays closed."; return; }
            Message = "Voice chat is on: it starts by itself with friends in your lobby or arena.";
            VoicePulse(true);
        }

        void LeaveVoice()
        {
            if (Group == null) return;
            VideoOff();
            if (_presence != null) _presence.Group = null;
            Group.Dispose(); Group = null; _inArena = false; Talk.GroupActive = false;
            _voiceNames = "";
            _voiceId = Guid.NewGuid().ToString("N"); // Commands drawn before LEAVE belong to the previous opt-in.
            _shell.CloseSound();
        }

        bool VoiceChanged(FriendsCommand c) =>
            c.Note.StartsWith("hangout/", StringComparison.Ordinal) &&
            (c.Id != (Group != null || _private && _ours != null ? _voiceId : "") ||
             c.Note != FriendsView.HangoutState(Data.AutoVoice, Group?.Muted));

        void VoiceCommand(FriendsCommand c)
        {
            if (_voiceId == "" || c.Id != _voiceId) { Message = "The lobby changed. Check it again."; return; }
            if (c.Op == "groupleave") { if (Group != null) SwitchVoice(false); return; }
            if (c.Op is "groupmute" or "groupunmute")
            {
                bool muted = c.Op == "groupmute";
                if (Group is { } group && group.Muted != muted)
                {
                    if (muted) group.Muted = true;
                    _shell.SetLobbyMicrophoneMuted(muted);
                    if (!muted) group.Muted = false;
                    Data.LobbyMuted = muted;
                    Save();
                }
                return;
            }
            if (c.Op != "groupjoin" || Group != null) return;
            if (!Data.Online || _presence == null || !_private || _ours == null || _game is not { HasExited: false })
            { Message = "Join a private Friends lobby with ONLINE on first."; return; }
            if (Talk.State != CallState.None || Talk.Closed) { Message = "End the current call first."; return; }
            if (!StartVoice(false)) return;
            Data.AutoVoice = Data.VoiceSet = true; Save();
            Message = "Voice chat is on, and starts by itself from now on. Only confirmed friends in your lobby hear you.";
            VoicePulse(true);
        }
    }
}
