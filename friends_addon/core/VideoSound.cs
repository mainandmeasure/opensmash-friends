// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Buffers.Binary;

namespace OpenSmash.FriendsCore
{
    // 20 ms at 15 kHz leaves room for the clock and the channel in 160 bytes.
    public static class VideoSound
    {
        public const int Bytes = 160, Frames = 960;
        public static bool Fine(ReadOnlySpan<byte> p, VideoKind kind) =>
            kind is VideoKind.Match or VideoKind.Screen && p.Length == Bytes && p[4] == (byte)kind && p[9] <= 88;
        public static uint Time(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt32LittleEndian(p);

        public static byte[] Pack(VideoKind kind, uint ms, ReadOnlySpan<short> stereo, ref int index)
        {
            if (stereo.Length != Frames * 2) throw new ArgumentException(nameof(stereo));
            var pcm = new short[VoiceCodec.Samples];
            int from = 0;
            for (int i = 0; i < 300; i++)
            {
                int end = (i + 1) * Frames / 300 * 2, sum = 0;
                for (int j = from; j < end; j++) sum += stereo[j];
                pcm[i] = (short)(sum / (end - from));
                from = end;
            }
            Array.Fill(pcm, pcm[299], 300, pcm.Length - 300);
            var p = new byte[Bytes];
            BinaryPrimitives.WriteUInt32LittleEndian(p, ms);
            p[4] = (byte)kind;
            VoiceCodec.Pack(0, pcm, ref index).AsSpan(0, Bytes - 5).CopyTo(p.AsSpan(5));
            return p;
        }

        public static short[]? Decode(ReadOnlySpan<byte> p)
        {
            if (p.Length != Bytes || !Fine(p, (VideoKind)p[4])) return null;
            var packet = new byte[VoiceCodec.PacketMax];
            p[5..].CopyTo(packet);
            if (!VoiceCodec.Unpack(packet, out _, out var pcm) || pcm == null) return null;
            var samples = new short[Frames];
            for (int i = 0; i < Frames; i++)
            {
                int at = i * 300 / Frames, part = i * 300 % Frames;
                samples[i] = (short)((pcm[at] * (Frames - part) + pcm[Math.Min(at + 1, 299)] * part) / Frames);
            }
            return samples;
        }
    }
}
