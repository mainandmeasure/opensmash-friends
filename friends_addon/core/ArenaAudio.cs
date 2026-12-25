// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenSmash.FriendsCore
{
    // Only a complete stock count, seen before and after the last knockout, can start a song.
    public sealed class ArenaFinish
    {
        int _mask, _me = -1, _eliminated;
        bool _uncertain;
        public int Winner { get; private set; } = -1;
        public bool Won => Winner >= 0 && Winner == _me;
        public void Look(Near.Scene scene, int players)
        {
            if (scene.Present == 0) return;
            Winner = -1;
            if (_uncertain || players is < 2 or > 8 || scene.Present != (1 << players) - 1 ||
                scene.Local != -1 && !scene.Has(scene.Local)) return;
            if (_mask != 0 && (_mask != scene.Present || _me != scene.Local)) { _uncertain = true; return; }
            int alive = 0, last = -1;
            for (int slot = 0; slot < players; slot++)
            {
                int n = scene.StocksOf(slot);
                if (n < 0) return;
                if (n == 0) { if (_mask != 0) _eliminated |= 1 << slot; continue; }
                if ((_eliminated & (1 << slot)) != 0) { _uncertain = true; return; }
                alive++; last = slot;
            }
            if (alive >= 2) { _mask = scene.Present; _me = scene.Local; }
            if (alive == 1 && _mask == scene.Present && _me == scene.Local) Winner = last;
        }
        /// <summary>the same fighters after the end (Near.Finale): the last stock is lost with it</summary>
        public void Over(Near.Scene scene)
        {
            if (_uncertain || Winner >= 0 || _mask == 0 || scene.Present != _mask) return;
            int alive = 0, last = -1;
            for (int slot = 0; slot < 8; slot++)
            {
                if (!scene.Has(slot)) continue;
                int n = scene.StocksOf(slot);
                if (n < 0) return;
                if (n > 0) { alive++; last = slot; }
            }
            if (alive == 1 && (_eliminated & (1 << last)) == 0) Winner = last;
        }
    }

    public sealed partial class LobbyVoice
    {
        // Separate sequence and queue: a clip cannot displace speech. Older peers discard this length.
        const int BoardHead = 10, BoardSize = BoardHead + VoiceCodec.PacketMax;
        sealed class Clip
        {
            public VoiceQueue Audio = new();
            public long Began, Next;
            public int Number = -1, Kind = -1;
        }
        readonly Clip _own = new();
        long _again, _beat, _victoryUntil, _fought = long.MinValue / 2;
        bool _busy, _quiet, _fighting;
        ulong _board;
        int _generation;
        string _winner = "";
        IReadOnlyList<string> _audience = Array.Empty<string>();

        internal void BeginFight()
        {
            lock (_gate)
            {
                Board(0, Array.Empty<string>(), true);
                _fighting = true;
                foreach (var p in _peers.Values) p.LastSlot = p.Slot;
            }
        }

        internal void BoardMute(bool mute)
        {
            lock (_gate)
            {
                if (_quiet == mute) return;
                _quiet = mute;
                if (mute) ClearBoard();
            }
        }

        void ClearBoard()
        {
            _generation++;
            _own.Audio = new();
            foreach (var p in _peers.Values) p.Sound = null;
        }

        /// <summary>a friend says that they won: who only watched knows it from them alone. Who has just fought has seen it, and does not ask</summary>
        public void Winner(string name)
        {
            lock (_gate)
            {
                long now = Environment.TickCount64;
                if (_board == 0 || _fighting || now - _fought < Known || now < _victoryUntil) return;
                (_winner, _victoryUntil) = (name, now + 12000);
            }
        }
        const int Known = 15000;

        internal void Board(ulong board, IReadOnlyList<string> audience, bool mute, int winner = -1)
        {
            lock (_gate)
            {
                if (_board != board || board != 0 && Environment.TickCount64 - _beat >= 500)
                {
                    ClearBoard();
                    _board = board;
                    _winner = "";
                    _victoryUntil = 0;
                }
                _beat = Environment.TickCount64;
                if (_fighting) (_fighting, _fought) = (false, _beat);   // (the first look after it)
                _audience = audience;
                BoardMute(mute);
                if (winner >= 0)
                {
                    var names = _peers.Values.Where(p => p.LastSlot == winner && Active(p)).Take(2).ToArray();
                    if (names.Length == 1) { _winner = names[0].Name; _victoryUntil = _beat + 12000; }
                }
            }
        }

        bool Ready(long now) => !_done && !_quiet && _board != 0 && now - _beat < 500 && Scene.Present == 0;
        bool Hears(Peer p) => Active(p) && _audience.Contains(p.Name);

        void ReadClip(Peer p, ReadOnlySpan<byte> frame)
        {
            long now = Environment.TickCount64;
            int kind = frame[1], number = BinaryPrimitives.ReadUInt16LittleEndian(frame[BoardHead..]);
            if (!Ready(now) || !Hears(p) || Silent.Contains(p.Name) || frame[0] != 1 ||
                BinaryPrimitives.ReadUInt64LittleEndian(frame[2..]) != _board ||
                kind > 8 || number >= (kind == 8 ? 500 : 35) || frame[BoardHead + 4] > 88 ||
                kind == 8 && (p.Name != _winner || now >= _victoryUntil)) return;
            var c = p.Sound ??= new Clip();
            // Another PC may return from results a little later.
            if (number == 0 || kind == 8 && c.Kind != 8 && number < 100)
            {
                if (now < c.Next || kind == 8 && c.Kind == 8) return;
                (c.Began, c.Next, c.Number, c.Kind) = (now - number * 20, now + 3000, -1, kind);
                c.Audio = new();
            }
            long age = now - c.Began;
            if (c.Kind != kind || number <= c.Number || age < number * 20 - 60 || age > number * 20 + 400) return;
            if (VoiceCodec.Unpack(frame[BoardHead..].ToArray(), out var step, out var pcm) && pcm != null)
            { c.Audio.Put(step, pcm); c.Number = number; }
        }

        static void MixClip(Clip? clip, int[] mix, int percent)
        {
            if (clip?.Audio.Take() is not { } pcm) return;
            for (int i = 0; i < pcm.Length; i++)
            {
                int sample = pcm[i] * percent / 100;
                mix[2 * i] += sample; mix[2 * i + 1] += sample;
            }
        }

        internal bool PlayClip(int kind, string file)
        {
            lock (_gate)
            {
                long now = Environment.TickCount64;
                if (kind is < 0 or > 8 || !Ready(now) || _busy || Muted || now < _again || !_peers.Values.Any(Hears)) return false;
                _again = now + 3000;
                _busy = true;
                int generation = _generation;
                _ = ArenaSounds.Quiet(() =>
                {
                    try
                    {
                        short[] samples;
                        if (kind == 8)
                        {
                            using var song = File.OpenRead(file);
                            if (song.Length is < 3200 or > 320000 || song.Length % 2 != 0) return false;
                            samples = new short[song.Length / 2];
                            song.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
                        }
                        else samples = ArenaSounds.Make(kind);
                        int index = 0;
                        long start = Environment.TickCount64;
                        for (ushort i = 0; i * VoiceCodec.Samples < samples.Length; i++)
                        {
                            int wait = (int)(start + i * 20 - Environment.TickCount64);
                            if (wait < -100) break;
                            if (wait > 0) Thread.Sleep(wait);
                            var pcm = new short[VoiceCodec.Samples];
                            int at = i * pcm.Length;
                            Array.Copy(samples, at, pcm, 0, Math.Min(pcm.Length, samples.Length - at));
                            byte[] packet = new byte[BoardSize];
                            packet[0] = 1; packet[1] = (byte)kind;
                            VoiceCodec.Pack(i, pcm, ref index).CopyTo(packet, BoardHead);
                            lock (_gate)
                            {
                                if (_generation != generation || !Ready(Environment.TickCount64) || Muted || !_peers.Values.Any(Hears)) break;
                                BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(2), _board);
                                foreach (var pair in _peers) if (Hears(pair.Value)) Write(pair.Key, pair.Value, packet);
                                if (i == 0) _own.Audio = new();
                                _own.Audio.Put(i, pcm);
                            }
                        }
                        return true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
                    finally { lock (_gate) _busy = false; }
                });
                return true;
            }
        }
    }

    public sealed partial class Engine
    {
        ArenaFinish? _finish;
        /// <summary>the fight that has just ended, with what everybody had left</summary>
        public Near.Scene Finale => OperatingSystem.IsWindows() && _game is { HasExited: false } g ? _doorway.Finale(g.Id) : Near.Scene.None;
        ulong _boardMark;
        void ArenaAudio(int phase, bool back, ArenaRoom room)
        {
            if (Group is not { } g) { _finish = null; return; }
            if (phase == 2)
            {
                if (_finish == null) { g.BeginFight(); _finish = new(); }
                var scene = g.Scene;
                _finish.Look(scene, Fighters.Players > 0 ? Fighters.Players : System.Numerics.BitOperations.PopCount((uint)scene.Present));
                return;
            }
            if (phase == 1) _finish = null;
            if (phase == 3) _finish?.Over(Finale);
            if (!back || phase != 0) { g.Board(0, Array.Empty<string>(), true); return; }
            g.Board(_boardMark, room.People, Data.BoardMuted, _finish is { Won: false } over ? over.Winner : -1);
            if (_finish?.Won == true && Data.VictorySet) g.PlayClip(8, VictoryFile);
            _finish = null;
        }
    }
}
