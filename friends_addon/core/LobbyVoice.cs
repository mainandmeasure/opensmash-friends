// SPDX-License-Identifier: GPL-3.0-or-later
// Private lobby voice is opt-in. No addresses are relayed and no voice is forwarded.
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
    public sealed class LobbyVoice : IDisposable
    {
        sealed class Peer
        {
            public string Name = "";
            public ulong Session, Last;
            public long Heard;
            public int Slot = -1;
            public VoiceQueue Audio = new();
            public VoiceTune.Balance Balance = new();
        }

        readonly object _gate = new();
        readonly Dictionary<IPEndPoint, Peer> _peers = new();
        readonly Action<IPEndPoint,byte[]> _send;
        readonly AesGcm _cipher;
        readonly ulong _session = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
        ulong _sequence;
        bool _done;
        public volatile Near.Scene Scene = Near.Scene.None;
        public volatile bool Muted;
        const int Header = 32, Meta = 25, Life = 4500;
        public LobbyVoice(string room, Action<IPEndPoint,byte[]> send)
        {
            if (!Friends.IsSecret(room)) throw new ArgumentException("Lobby voice requires a private invite.");
            _send = send;
            _cipher = new AesGcm(SHA256.HashData(Encoding.UTF8.GetBytes("OpenSmash Friends lobby voice 1|" + room)), 16);
        }

        static bool Active(Peer p) => p.Heard != 0 && Environment.TickCount64 - p.Heard < Life;
        public string Names { get { lock (_gate) return string.Join(", ", _peers.Values.Where(Active).Select(p => p.Name).OrderBy(s => s)); } }

        public void Refresh(Dictionary<IPEndPoint,string> friends, bool announce)
        {
            lock (_gate)
            {
                if (_done) return;
                foreach (var to in _peers.Keys.ToArray())
                    if (!friends.TryGetValue(to, out var name) || _peers[to].Name != name) _peers.Remove(to);
                foreach (var f in friends)
                {
                    if (!_peers.TryGetValue(f.Key, out var p)) _peers[f.Key] = p = new Peer { Name = f.Value };
                    if (p.Heard != 0 && !Active(p)) { p.Heard = 0; p.Audio = new(); p.Slot = -1; }
                    if (announce) Write(f.Key, p, Array.Empty<byte>());
                }
            }
        }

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
            _cipher.Encrypt(packet.AsSpan(4,12), clear, packet.AsSpan(Header), packet.AsSpan(16,16), "OSFG"u8);
            _send(to, packet);
        }

        public void Receive(IPEndPoint from, byte[] packet)
        {
            int n = packet.Length - Header - Meta;
            if (n is not (0 or 1 or 2 or VoiceCodec.PacketMax) || !packet.AsSpan().StartsWith("OSFG"u8)) return;
            lock (_gate)
            {
                if (_done || !_peers.TryGetValue(from, out var p)) return;
                Span<byte> clear = stackalloc byte[Meta + n];
                try { _cipher.Decrypt(packet.AsSpan(4,12), packet.AsSpan(Header), packet.AsSpan(16,16), clear, "OSFG"u8); }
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
                p.Heard = Environment.TickCount64;
                p.Slot = clear[24] - 1;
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
                foreach (var p in _peers.Values)
                {
                    if (!Active(p) || p.Audio.Take() is not { } pcm) continue;
                    int slot = p.Slot;
                    // An ambiguous position can center a voice, but never restore speech from a silent slot.
                    if (scene.Muted(slot)) continue;
                    if (slot == scene.Local || slot < 0 || _peers.Values.Any(q => q != p && Active(q) && q.Slot == slot)) slot = -1;
                    var (gain, pan) = scene.Mix(slot);
                    p.Balance.Add(pcm, mix, gain, pan);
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
                _peers.Clear(); _cipher.Dispose();
            }
        }
    }

    public sealed partial class Engine
    {
        public LobbyVoice? Group { get; private set; }
        string _voiceRoom = "", _voiceId = "", _voiceNames = "";
        long _pulse;

        void SetVoiceRoom(string room)
        {
            _voiceRoom = Friends.IsSecret(room) ? room : "";
            _voiceId = _voiceRoom.Length == 0 ? "" : Guid.NewGuid().ToString("N");
        }

        public void VoicePulse(bool immediate = false)
        {
            if (Group is not { } group) return;
            if (_presence == null || !Data.Online || !_private || _ours == null || _game is not { HasExited: false })
            { LeaveVoice(); Changed(); return; }
            bool pulse = Environment.TickCount64 >= _pulse;
            if (!pulse && !immediate) return;
            if (pulse) _pulse = Environment.TickCount64 + 1000;
            var peers = new Dictionary<IPEndPoint,string>();
            foreach (var f in Data.List)
                if (f.By.Length == 0 && f.Seen != null && !Data.IsBlocked(f.Name) && f.Code.Length > 0 &&
                    !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) is { } to &&
                    _presence.StateOf(to.Address) is "hosting" or "playing") peers.TryAdd(to, f.Name);
            group.Refresh(peers, pulse);
            string names = group.Names;
            if (_voiceNames != names) { _voiceNames = names; Changed(); }
        }

        void LeaveVoice()
        {
            if (Group == null) return;
            if (_presence != null) _presence.Group = null;
            Group.Dispose(); Group = null; Talk.GroupActive = false;
            _voiceNames = "";
            _voiceId = Guid.NewGuid().ToString("N"); // Commands drawn before LEAVE belong to the previous opt-in.
            _shell.CloseSound();
        }

        void VoiceCommand(FriendsCommand c)
        {
            if (_voiceId == "" || c.Id != _voiceId) { Message = "The lobby changed. Check it again."; return; }
            if (c.Op == "groupleave") { LeaveVoice(); Message = "Left lobby voice."; return; }
            if (c.Op is "groupmute" or "groupunmute")
            {
                bool muted = c.Op == "groupmute";
                if (Group is { } group && group.Muted != muted)
                {
                    if (muted) group.Muted = true;
                    _shell.SetLobbyMicrophoneMuted(muted);
                    if (!muted) group.Muted = false;
                }
                return;
            }
            if (c.Op != "groupjoin" || Group != null) return;
            if (!Data.Online || _presence == null || !_private || _ours == null || _game is not { HasExited: false })
            { Message = "Join a private Friends lobby with ONLINE on first."; return; }
            if (Talk.State != CallState.None || Talk.Closed) { Message = "End the current call first."; return; }
            var voice = new LobbyVoice(_voiceRoom, _presence.SendGroup);
            _presence.Group = Group = voice;
            Talk.GroupActive = true; _pulse = 0;
            if (_shell.OpenSound(voice.Send) == null) { LeaveVoice(); Message = "No microphone or speakers found."; return; }
            Message = "Lobby voice is on. Only friends who join this lobby voice can hear you.";
            VoicePulse(true);
        }
    }
}
