// SPDX-License-Identifier: GPL-3.0-or-later
// A call's sound: 16000 samples a second, 20 ms a packet, 4 bits a sample (IMA ADPCM): 8 kB a second, next to nothing beside
// a match. Each packet stands for itself, so a lost one is a short gap and no more.
#nullable enable
using System;
using System.Collections.Generic;

namespace OpenSmash.FriendsCore
{
    public static class VoiceCodec
    {
        public const int Rate = 16000, Samples = 320, PacketMax = 2 + 3 + Samples / 2;
        static readonly int[] Move = { -1, -1, -1, -1, 2, 4, 6, 8 };
        static readonly int[] Steps = MakeSteps();
        static int[] MakeSteps()
        {
            var s = new int[89];
            double v = 7;
            for (int i = 0; i < 89; i++) { s[i] = (int)Math.Min(32767, Math.Round(v)); v *= 1.1; }
            return s;
        }

        static int One(int code, ref int at, ref int index)
        {
            int step = Steps[index], d = step >> 3;
            if ((code & 4) != 0) d += step;
            if ((code & 2) != 0) d += step >> 1;
            if ((code & 1) != 0) d += step >> 2;
            at = Math.Clamp((code & 8) != 0 ? at - d : at + d, -32768, 32767);
            index = Math.Clamp(index + Move[code & 7], 0, 88);
            return at;
        }

        /// <summary>number, then the state the sound begins with, then the sound. index is carried from packet to packet.</summary>
        public static byte[] Pack(ushort number, short[] pcm, ref int index)
        {
            var p = new byte[PacketMax];
            int at = pcm[0];
            p[0] = (byte)number; p[1] = (byte)(number >> 8); p[2] = (byte)at; p[3] = (byte)(at >> 8); p[4] = (byte)index;
            for (int i = 0; i < Samples; i++)
            {
                int d = pcm[i] - at, step = Steps[index], code = 0;
                if (d < 0) { code = 8; d = -d; }
                if (d >= step) { code |= 4; d -= step; }
                if (d >= step >> 1) { code |= 2; d -= step >> 1; }
                if (d >= step >> 2) code |= 1;
                One(code, ref at, ref index);
                p[5 + i / 2] |= (byte)(i % 2 == 0 ? code : code << 4);
            }
            return p;
        }

        /// <summary>a packet of silence: "I am still here"</summary>
        public static byte[] Quiet(ushort number) => new[] { (byte)number, (byte)(number >> 8) };

        public static bool Unpack(byte[] p, out ushort number, out short[]? pcm)
        {
            pcm = null;
            number = 0;
            if (p.Length is not (2 or PacketMax)) return false;
            number = (ushort)(p[0] | p[1] << 8);
            if (p.Length == 2) return true;
            int at = (short)(p[2] | p[3] << 8), index = p[4];
            if (index > 88) return false;
            pcm = new short[Samples];
            for (int i = 0; i < Samples; i++) pcm[i] = (short)One(p[5 + i / 2] >> (i % 2 * 4) & 15, ref at, ref index);
            return true;
        }
    }

    /// <summary>puts the packets in order and smooths out how unevenly they arrive. Put and Take come from different threads.</summary>
    public sealed class VoiceQueue
    {
        const int Start = 3, Most = 10;   // 60 ms are kept before it plays; more than 200 ms are thrown away
        readonly SortedDictionary<int, short[]> _waiting = new();
        int _next = -1, _last = -1, _missed;
        bool _plays;
        short[]? _before;

        int _level, _at;
        public int Speaking => unchecked((uint)(Environment.TickCount - System.Threading.Volatile.Read(ref _at))) < 260 ? _level : 0;
        public void Measure(short[] pcm)
        {
            int sum = 0;
            foreach (short sample in pcm) sum += Math.Abs((int)sample);
            if (sum < 80 * pcm.Length || pcm.Length == 0) return;
            _level = sum / pcm.Length;
            System.Threading.Volatile.Write(ref _at, Environment.TickCount);
        }

        public void Put(ushort number, short[] pcm)
        {
            lock (_waiting)
            {
                int n = number;
                if (_last >= 0) n = _last + (short)(number - (ushort)_last);   // (the number begins again after 65535)
                if (n < 0 || _plays && n < _next) return;
                if (_last >= 0 && Math.Abs(n - _last) > 500) { _waiting.Clear(); _plays = false; }
                _last = Math.Max(n, _last);
                _waiting[n] = pcm;
                while (_waiting.Count > Most) { int first = First(); _waiting.Remove(first); _next = first + 1; }
            }
        }

        int First() { foreach (int k in _waiting.Keys) return k; return -1; }

        /// <summary>the next 20 ms, null: silence</summary>
        public short[]? Take()
        {
            lock (_waiting)
            {
                if (!_plays)
                {
                    if (_waiting.Count < Start) return null;
                    _plays = true; _next = First(); _missed = 0;
                }
                if (_waiting.Remove(_next++, out var pcm)) { _missed = 0; return _before = pcm; }
                if (_waiting.Count == 0 && ++_missed >= 5 || _missed > 25) { _plays = false; _before = null; return null; }
                if (_waiting.Count > 0 && First() > _next + 2) _next = First();   // (they were silent for a while: no waiting it out)
                if (_before == null) return null;
                var fade = new short[_before.Length];   // (a lost packet: the one before it once more, fading)
                for (int i = 0; i < fade.Length; i++) fade[i] = (short)(_before[i] * (fade.Length - i) / fade.Length);
                _before = null;
                return fade;
            }
        }
    }
}
