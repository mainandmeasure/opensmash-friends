// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class ArenaSounds
    {
        const int Rate = VoiceCodec.Rate;
        public static short[] Make(int which)
        {
            if (which is < 0 or > 7) return Array.Empty<short>();
            int blocks = which switch { 0 => 12, 1 => 23, 2 => 29, 3 => 18, 4 => 25, 5 => 35, 6 => 16, _ => 31 };
            var pcm = new short[blocks * VoiceCodec.Samples];
            double phase = 0, wind = 0;
            var noise = new Random(17);
            for (int i = 0; i < pcm.Length; ++i)
            {
                double t = (double)i / Rate, x = (double)i / pcm.Length;
                double pitch = which switch
                {
                    0 => 220 + 950 * x, 1 => 540 + 160 * Math.Sin(50 * t) * (1 - x),
                    2 => 85 + 300 * Math.Exp(-30 * t), 3 => 1550 - 1380 * x,
                    4 => 600 + 180 * Math.Sin(t * 80), 5 => 180 + 470 * x,
                    6 => 260 - 180 * x, _ => 1350 + 450 * Math.Sin(t * 37)
                };
                phase += Math.Tau * pitch / Rate;
                wind = wind * .74 + .26 * (noise.NextDouble() * 2 - 1);
                double tone = Math.Sin(phase);
                double wave = which switch
                {
                    2 => .5 * tone + wind, 4 => tone * Math.Pow(Math.Sin(t * 23), 2),
                    5 => wind * (1 + .7 * Math.Sin(phase)), 6 => Math.Tanh(4 * tone),
                    7 => .55 * tone + .4 * Math.Sin(phase * 1.43), _ => tone
                };
                pcm[i] = (short)(9600 * wave * Math.Min(1, t * 180) * Math.Pow(1 - x, 1.4));
            }
            return pcm;
        }

        // Read only the chosen excerpt. Never accept a URL, compressed stream or a chunk beyond EOF.
        public static short[] Wave(Stream file)
        {
            using var r = new BinaryReader(file, System.Text.Encoding.ASCII, true);
            if (file.Length < 44 || r.ReadUInt32() != 0x46464952 || r.ReadUInt32() + 8L != file.Length ||
                r.ReadUInt32() != 0x45564157) return [];
            int channels = 0, rate = 0;
            for (int chunk = 0; chunk < 64 && file.Position + 8 <= file.Length; chunk++)
            {
                uint tag = r.ReadUInt32(), size = r.ReadUInt32();
                long end = file.Position + size;
                if (end > file.Length) return [];
                if (tag == 0x20746d66)
                {
                    if (size < 16 || r.ReadUInt16() != 1) return [];
                    channels = r.ReadUInt16(); rate = r.ReadInt32();
                    if (channels is not (1 or 2) || rate is < 8000 or > 96000 || r.ReadInt32() != rate * channels * 2 ||
                        r.ReadUInt16() != channels * 2 || r.ReadUInt16() != 16) return [];
                }
                if (tag == 0x61746164 && channels > 0)
                {
                    if (size % (2 * channels) != 0) return [];
                    int frames = (int)Math.Min(rate * 10L, size / (2 * channels));
                    if (frames < rate / 10) return [];
                    var pcm = new short[(long)frames * Rate / rate];
                    int at = 0, value = 0;
                    for (int i = 0; i < pcm.Length; i++)
                    {
                        int until = (int)((long)(i + 1) * rate / Rate), total = 0, n = 0;
                        while (at < until)
                        {
                            value = r.ReadInt16();
                            if (channels == 2) value = (value + r.ReadInt16()) / 2;
                            total += value; n++; at++;
                        }
                        // A gentle attack and tail, and headroom for speech.
                        pcm[i] = (short)((n == 0 ? value : total / n) * Math.Min(320, Math.Min(i, pcm.Length - 1 - i)) / 640);
                    }
                    return pcm;
                }
                file.Position = end + (size & 1);
            }
            return [];
        }

        internal static Task<T> Quiet<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            new Thread(() => { try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } })
                { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            return done.Task;
        }
    }

    public sealed partial class Friends
    {
        public bool BoardMuted { get; set; }
        public bool VictorySet { get; set; }
    }

    public sealed partial class Engine
    {
        string VictoryFile => Path.Combine(_dir, "victory.pcm");
        bool _choosing;
        public void MuteBoard(bool mute) { Data.BoardMuted = mute; Group?.BoardMute(mute); Save(); }
        public async Task<string> ChooseVictory(string path)
        {
            if (_choosing) return "One moment";
            _choosing = true;
            try
            {
                if (path.Length == 0)
                {
                    Data.VictorySet = false;
                    File.Delete(VictoryFile);
                    return Save() ? "Song removed" : "Could not save";
                }
                string dest = VictoryFile;
                bool ok = await ArenaSounds.Quiet(() =>
                {
                    if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
                        !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                        new DriveInfo(path).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
                    using var file = File.OpenRead(path);
                    var pcm = ArenaSounds.Wave(file);
                    if (pcm.Length == 0) return false;
                    var bytes = new byte[pcm.Length * 2];
                    Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(dest + ".new", bytes);
                    File.Move(dest + ".new", dest, true);
                    return true;
                });
                if (!ok) return "Choose a 16-bit WAV";
                Data.VictorySet = true;
                return Save() ? "Song saved" : "Could not save";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return "Could not read the song"; }
            finally { _choosing = false; }
        }

        public bool PlayBoard(int which) => which is >= 0 and < 8 && ArenaState != null && Group?.PlayClip(which, "") == true;
    }
}
