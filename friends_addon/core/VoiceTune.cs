// SPDX-License-Identifier: GPL-3.0-or-later
// How a player wants calls to sound: volumes, from which loudness on they are sent, and a key to hold instead.
#nullable enable
using System;
using System.Linq;

namespace OpenSmash.FriendsCore
{
    /// <summary>Microphone, Speakers: 0 to 300 %. Sense: 0 (only loud speech is sent) to 100 (everything), 50 by itself. Key: a Windows key code, 0: no key has to be held. Funny: VoiceFx. Near: 1, a friend's voice fades with the distance in a fight</summary>
    public sealed record VoiceTune(int Microphone = 100, int Speakers = 100, int Sense = 50, int Key = 0, int Near = 1, int Funny = VoiceFx.Some)
    {
        public static VoiceTune Read(string? text)
        {
            var n = (text ?? "").Split(',').Select(t => int.TryParse(t, out int v) ? v : -1).ToArray();
            return n.Length is not (5 or 6) || n.Any(v => v < 0) ? new() : new(Math.Min(n[0], 300), Math.Min(n[1], 300), Math.Min(n[2], 100), CanHold(n[3]) ? n[3] : 0, Math.Min(n[4], 1), n.Length == 6 ? Math.Min(n[5], VoiceFx.All) : VoiceFx.Some);
        }
        public override string ToString() => $"{Microphone},{Speakers},{Sense},{Key},{Near},{Funny}";

        /// <summary>not the mouse's two buttons, Escape or the Windows keys</summary>
        public static bool CanHold(int key) => key is > 3 and < 255 and not 27 and not 91 and not 92;

        /// <summary>louder than this is speech, in a room with this much noise</summary>
        public double Gate(double floor) => Sense >= 100 ? -1 : Math.Max(180, floor * 2.5) * Math.Pow(4, (50 - Sense) / 50.0);

        /// <summary>how loud somebody is whose fighter is that far away. In a real fight two are mostly 10 to 80 apart, and a KO ends at 180 to 250</summary>
        public static double Loudness(double apart) => !(apart > 80) ? 1 : Math.Max(.05, Math.Pow(Math.Max(0, 1 - (apart - 80) / 160), 1.5));

        /// <summary>from what it was to what it shall be, without a click: a fifth of the way in these 20 ms</summary>
        public static void Fade(short[] pcm, ref double now, double to)
        {
            double from = now;
            now = Math.Abs(to - from) < .005 ? to : from + (to - from) * .2;
            if (from >= 1 && now >= 1) return;
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(pcm[i] * (from + (now - from) * i / pcm.Length));
        }

        // Smooth each channel across the block. A center voice plays at its original level.
        public sealed class Balance
        {
            double _l = 1, _r = 1;
            public void Add(short[] pcm, int[] mix, float gain, float pan)
            {
                double l = gain * Math.Sqrt(1 - Math.Max(0, pan)), r = gain * Math.Sqrt(1 + Math.Min(0, pan));
                double left = _l, right = _r;
                _l = Math.Abs(l - left) < .005 || gain == 0 ? l : left + (l - left) * .2;
                _r = Math.Abs(r - right) < .005 || gain == 0 ? r : right + (r - right) * .2;
                if (gain == 0) return;
                for (int i = 0; i < pcm.Length; i++)
                {
                    double t = (double)i / pcm.Length;
                    mix[2*i] += (int)(pcm[i] * (left + (_l - left) * t));
                    mix[2*i+1] += (int)(pcm[i] * (right + (_r - right) * t));
                }
            }
        }

        public static void Louder(short[] pcm, int percent)
        {
            if (percent == 100) return;
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)Math.Clamp(pcm[i] * percent / 100, short.MinValue, short.MaxValue);
        }
    }
}
