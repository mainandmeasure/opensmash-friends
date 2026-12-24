// SPDX-License-Identifier: GPL-3.0-or-later
// The notification sound, and a call's microphone and speakers (winmm: every Windows has it).
#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static class Chime
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string? file, nint module, uint flags);
        [DllImport("winmm.dll", EntryPoint = "PlaySound")] static extern bool PlayBytes(nint data, nint module, uint flags);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int mciSendString(string command, StringBuilder? answer, int size, nint window);
        static nint _pinned;
        static bool _plays;   // since the last Stop

        /// <summary>whatever still plays ends now</summary>
        public static void Stop()
        {
            if (!_plays) return;
            _plays = false;
            PlaySound(null, 0, 0);
            mciSendString("close osfchime", null, 0, 0);
        }

        /// <summary>the sound for this (core\Sounds.cs), else the one that came with Friends</summary>
        public static void Play(string what)
        {
            Stop();
            string file = Sounds.Find(FriendsPlace.Folder, what);
            if (file.Length == 0 && what.EndsWith(Sounds.Select) || file.Length == 0 && what.EndsWith(Sounds.Back)) return;   // (a button: the game's own sound, or none)
            _plays = true;
            if (file.EndsWith(".mp3"))
            {
                if (mciSendString("open \"" + file + "\" type mpegvideo alias osfchime", null, 0, 0) == 0)
                {
                    mciSendString("setaudio osfchime volume to 120", null, 0, 0);   // (of 1000)
                    if (mciSendString("play osfchime", null, 0, 0) == 0) return;
                }
            }
            byte[]? wave = null;
            try { if (file.EndsWith(".wav")) wave = Softly(File.ReadAllBytes(file)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (wave == null)
            {
                using var s = typeof(Chime).Assembly.GetManifestResourceStream("notify.wav")!;
                wave = new byte[s.Length];
                s.ReadExactly(wave);
                wave = Softly(wave);
            }
            if (wave == null) return;
            if (_pinned != 0) Marshal.FreeHGlobal(_pinned);   // (Stop has ended what played from it)
            _pinned = Marshal.AllocHGlobal(wave.Length);   // (Windows reads it while it plays)
            Marshal.Copy(wave, 0, _pinned, wave.Length);
            PlayBytes(_pinned, 0, 4 | 1 | 2);   // MEMORY, ASYNC, NODEFAULT
        }

        /// <summary>a notice is heard beside the game, never over it: no sound is louder than this part of the loudest there is</summary>
        internal const double Loudest = .11;
        /// <summary>that WAV of 16 bits at its quiet level; null: it is another kind, which cannot be made quieter here</summary>
        internal static byte[]? Softly(byte[] wave)
        {
            if (wave.Length < 44 || BitConverter.ToUInt32(wave, 0) != 0x46464952 || BitConverter.ToUInt32(wave, 8) != 0x45564157) return null;
            int bits = 0;
            for (long at = 12; at + 8 <= wave.Length;)
            {
                uint what = BitConverter.ToUInt32(wave, (int)at);
                long size = Math.Min(BitConverter.ToUInt32(wave, (int)at + 4), wave.Length - at - 8);
                if (what == 0x20746d66 && size >= 16) bits = BitConverter.ToUInt16(wave, (int)at + 8) is 1 or 0xFFFE ? BitConverter.ToUInt16(wave, (int)at + 22) : 0;
                if (what == 0x61746164)
                {
                    if (bits != 16) return null;
                    var all = MemoryMarshal.Cast<byte, short>(wave.AsSpan((int)at + 8, (int)(size & ~1L)));
                    int peak = 1;
                    foreach (short v in all) peak = Math.Max(peak, Math.Abs((int)v));
                    double by = Math.Min(1, Loudest * 32767 / peak);
                    for (int i = 0; i < all.Length; i++) all[i] = (short)Math.Round(all[i] * by);
                    return wave;
                }
                at += 8 + size + (size & 1);
            }
            return null;
        }
    }

    /// <summary>one call's sound, on a thread of its own. The microphone is open only while this lives.</summary>
    sealed unsafe class Voice : IDisposable
    {
        const int Buffers = 4, InputBytes = VoiceCodec.Samples * sizeof(short);
        readonly Action<byte[]> _send;
        readonly VoiceQueue _queue = new();
        readonly AutoResetEvent _wake = new(false);
        readonly Thread _thread;
        nint _in, _out, _memory;
        readonly int _outputChannels = 1;
        int OutputBytes => InputBytes * _outputChannels;
        volatile bool _end;
        volatile bool _muted;
        volatile int _skip;   // what was recorded while muted is not sent after it either
        public bool Muted { get => _muted; set { if (value) _skip = Buffers + 1; _muted = value; } }
        volatile bool _free;   // Windows has given everything back
        readonly ManualResetEventSlim _begun = new(false);
        volatile bool _heardMe, _lost;
        bool[] _with = Array.Empty<bool>();   // the buffers that Windows may still have
        // Sessions that Windows did not give back yet, a pulled out headset's for example: their memory and their event stay whole until it does.
        static readonly List<Voice> _held = new();

        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Format { public ushort Tag, Channels; public uint Rate, PerSecond; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)] struct Head { public nint Data; public uint Length, Recorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }
        [DllImport("winmm.dll")] static extern int waveInOpen(out nint h, uint device, in Format f, nint callback, nint instance, uint flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(nint h);
        [DllImport("winmm.dll")] static extern int waveInReset(nint h);
        [DllImport("winmm.dll")] static extern int waveInClose(nint h);
        [DllImport("winmm.dll")] static extern int waveOutOpen(out nint h, uint device, in Format f, nint callback, nint instance, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(nint h, Head* b, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(nint h);
        [DllImport("winmm.dll")] static extern int waveOutClose(nint h);

        volatile int _level, _number;
        /// <summary>for whichever call is on: read anew for every 20 ms, so a change is heard at once</summary>
        public static volatile VoiceTune Tuned = new();
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        /// <summary>how loud the friend is by the distance in the fight (Near.cs)</summary>
        public static volatile float Distance = 1;
        public volatile Near.Scene Scene = Near.Scene.None;
        public volatile LobbyVoice? Group;
        bool SceneMuted { get { var scene = Scene; return scene.Muted(scene.Local); } }
        /// <summary>it is being sent right now</summary>
        public int OtherLevel => _queue.Speaking;
        public bool Speaking => _speaking;
        volatile bool _speaking;
        /// <summary>how loud the microphone is right now (0 to 32767)</summary>
        public int Level => _level;
        public ushort Next => (ushort)_number;   // the number of the next packet: a call goes on with it on other devices
        public bool HasMicrophone => _in != 0 && !_lost;
        /// <summary>it worked in this call, and does not any more</summary>
        public bool MicrophoneLost => _lost && _heardMe;

        Voice(Action<byte[]> send, bool made, string mic, string speakers, ushort from)
        {
            _send = send;
            _number = from;
            if (!made)
            {
                var f = new Format { Tag = 1, Channels = 1, Rate = VoiceCodec.Rate, PerSecond = VoiceCodec.Rate * 2, Align = 2, Bits = 16 };
                nint wake = _wake.SafeWaitHandle.DangerousGetHandle();
                uint device = SoundDevice.Find(speakers, false);
                var stereo = f;
                stereo.Channels = 2;
                stereo.Align *= 2;
                stereo.PerSecond *= 2;
                if (waveOutOpen(out _out, device, stereo, wake, 0, 0x50000) == 0) _outputChannels = 2;
                else if (waveOutOpen(out _out, device, f, wake, 0, 0x50000) != 0) _out = 0;   // (Windows tells by the event)
                if (waveInOpen(out _in, SoundDevice.Find(mic, true), f, wake, 0, 0x50000) != 0) _in = 0;
            }
            _thread = new Thread(made ? Tone : Work) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "voice" };
        }

        /// <summary>null: this PC has neither a microphone nor speakers. made: a tone in place of a microphone, nothing is heard (tests)</summary>
        public static Voice? Open(Action<byte[]> send, bool made, string mic = "", string speakers = "", ushort from = 0, bool muted = false,
            Near.Scene? scene = null, LobbyVoice? group = null)
        {
            lock (_held) foreach (var old in _held.ToList()) if (!old._thread.IsAlive && old.Release(1)) { old._wake.Dispose(); _held.Remove(old); }
            var v = new Voice(send, made, mic, speakers, from) { Scene = scene ?? Near.Scene.None, Group = group };
            if (!made && v._in == 0 && v._out == 0) { v._wake.Dispose(); return null; }
            if (muted) v.Muted = true;   // (before its thread runs: not one packet of a muted microphone goes out)
            v._thread.Start();
            v._begun.Wait(2000);   // (then it is known whether the microphone really records)
            if (!made && !v.HasMicrophone && v._out == 0) { v.Dispose(); return null; }
            return v;
        }

        public void Heard(byte[] packet) { if (VoiceCodec.Unpack(packet, out ushort n, out var pcm) && pcm != null) _queue.Put(n, pcm); }

        readonly VoiceQueue _tests = new();
        int _test;
        /// <summary>a sound of this PC's own beside the friend's voice, in the order it comes: the numbers in the packets start anew with every sound</summary>
        public void Test(byte[] packet) { if (VoiceCodec.Unpack(packet, out _, out var pcm) && pcm != null) _tests.Put((ushort)Interlocked.Increment(ref _test), pcm); }

        /// <summary>what was really recorded, then silence: a buffer can come back short, with an earlier sound behind it. How many samples</summary>
        public static int Take(ReadOnlySpan<byte> buffer, uint recorded, short[] into)
        {
            int n = (int)Math.Min(recorded, (uint)Math.Min(buffer.Length, into.Length * 2)) / 2;
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer[..(n * 2)]).CopyTo(into);
            into.AsSpan(n).Clear();
            return n;
        }

        const int StillPlaying = 33;   // WAVERR_STILLPLAYING

        void Tone()
        {
            ushort n = Next; int index = 0; double at = 0;
            var pcm = new short[VoiceCodec.Samples];
            _begun.Set();
            while (!_end)
            {
                for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(6000 * Math.Sin(at += 2 * Math.PI * 440 / VoiceCodec.Rate));
                _send(_muted || SceneMuted ? VoiceCodec.Quiet(n++) : VoiceCodec.Pack(n++, pcm, ref index));
                _number = n;
                _queue.Take();
                _wake.WaitOne(20);
            }
            _free = true;
        }

        Head* At(int i)
        {
            int captureSize = sizeof(Head) + InputBytes;
            int playbackSize = sizeof(Head) + OutputBytes;
            int offset = i < Buffers ? i * captureSize : Buffers * captureSize + (i - Buffers) * playbackSize;
            return (Head*)(_memory + offset);
        }

        void Work()
        {
            int size = sizeof(Head), total = Buffers * (2 * size + InputBytes + OutputBytes);
            _memory = Marshal.AllocHGlobal(total);
            new Span<byte>((void*)_memory, total).Clear();
            var ready = _with = new bool[2 * Buffers];   // prepared: Windows may have it
            int recording = 0;
            try
            {
            for (int i = 0; i < 2 * Buffers; i++)
            {
                var b = At(i);
                b->Data = (nint)b + size; b->Length = (uint)(i < Buffers ? InputBytes : OutputBytes);
                if (i < Buffers) { if (_in != 0) { ready[i] = waveInPrepareHeader(_in, b, size) == 0; if (ready[i] && waveInAddBuffer(_in, b, size) == 0) recording++; } }
                else if (_out != 0) { ready[i] = waveOutPrepareHeader(_out, b, size) == 0; if (ready[i]) b->Flags |= 1; }   // (done: free to be filled)
            }
            if (_in != 0 && (recording < Buffers || waveInStart(_in) != 0)) _lost = true;   // (opened, but nothing would ever be recorded)
            _begun.Set();
            ushort n = Next; int index = 0, open = 0, quiet = 0, nextIn = 0, nextOut = Buffers;
            double floor = 200;
            var pcm = new short[VoiceCodec.Samples];
            var adjusted = new short[VoiceCodec.Samples];
            var mix = new int[VoiceCodec.Samples * 2];
            var balance = new VoiceTune.Balance();
            var effects = new VoiceFx();
            int sceneSkip = 0;
            long said = Environment.TickCount64;
            while (!_end)
            {
                _wake.WaitOne(100);
                if (SceneMuted) { sceneSkip = Buffers + 1; _speaking = false; }
                while (_in != 0 && !_lost && !_end && (At(nextIn)->Flags & 1) != 0)
                {
                    var b = At(nextIn);
                    int got = Take(new ReadOnlySpan<byte>((void*)b->Data, InputBytes), b->Recorded, pcm);
                    b->Flags &= ~1u; b->Recorded = 0;
                    if (got > 0) _heardMe = true;
                    if (waveInAddBuffer(_in, b, size) != 0) { _lost = true; break; }
                    nextIn = (nextIn + 1) % Buffers;
                    if (_muted) _skip = Buffers + 1; else if (_skip > 0) _skip--;
                    bool sceneMuted = SceneMuted;
                    if (sceneMuted) sceneSkip = Buffers + 1; else if (sceneSkip > 0) sceneSkip--;
                    if (got == 0) continue;   // (it came back empty: nothing was said, and nothing is known of the room's noise)
                    var tuned = Tuned;
                    VoiceTune.Louder(pcm, tuned.Microphone);
                    // only speech goes out: louder than the room's own noise, and a moment after it
                    double sum = 0;
                    foreach (short v in pcm) sum += (double)v * v;
                    double loud = Math.Sqrt(sum / pcm.Length);
                    _level = (int)loud;
                    floor = loud < floor ? floor * .9 + loud * .1 : Math.Min(floor * 1.002 + .05, 1500);
                    if (tuned.Key != 0) { if (GetAsyncKeyState(tuned.Key) < 0) open = 10; else if (open > 0) open--; }   // (the key is held, and a moment after it)
                    else if (loud > tuned.Gate(floor)) open = 20; else if (open > 0) open--;
                    _speaking = open > 0 && !_muted && !sceneMuted && _skip == 0 && sceneSkip == 0;
                    if (_speaking && !_muted && !SceneMuted) { _send(VoiceCodec.Pack(n++, pcm, ref index)); quiet = 0; said = Environment.TickCount64; }
                    else if (quiet++ == 0) n += 1;
                }
                if (Environment.TickCount64 - said > 1000) { _send(VoiceCodec.Quiet(n++)); said = Environment.TickCount64; }
                _number = n;
                while (_out != 0 && !_end && (At(nextOut)->Flags & 1) != 0)
                {
                    var b = At(nextOut);
                    Array.Clear(mix);
                    int volume = Tuned.Speakers;
                    var scene = Scene;
                    if (Group == null) effects.Look(scene, scene.Local is 0 or 1 ? 1 - scene.Local : -1, Tuned.Funny, Environment.TickCount64);
                    var group = Group;
                    if (group != null) group.Mix(mix, scene);
                    else if (_queue.Take() is { } sound)
                    {
                        _queue.Measure(sound);
                        if (volume != 100)
                        {
                            sound.CopyTo(adjusted, 0);
                            VoiceTune.Louder(adjusted, volume);
                            sound = adjusted;
                        }
                        effects.Apply(sound);
                        var (gain, pan) = scene.Local is 0 or 1 ? scene.Mix(1 - scene.Local) : (Distance, 0f);
                        balance.Add(sound, mix, gain, _outputChannels == 2 ? pan : 0);
                    }
                    var playback = new Span<short>((void*)b->Data, VoiceCodec.Samples * _outputChannels);
                    WritePlayback(playback, _outputChannels, mix, _tests.Take(), group != null ? volume : 100);
                    b->Flags &= ~1u;
                    if (waveOutWrite(_out, b, size) != 0) { b->Flags |= 1; break; }   // (the headset was pulled out: tried again)
                    nextOut = nextOut + 1 < 2 * Buffers ? nextOut + 1 : Buffers;
                }
            }
            }
            finally
            {
                _begun.Set();
                _free = Release(50);
            }
        }

        static void WritePlayback(Span<short> playback, int channels, int[] mix, short[]? test, int volume)
        {
            for (int i = 0; i < VoiceCodec.Samples; i++)
            {
                int left = mix[2 * i], right = mix[2 * i + 1];
                // Feedback replaces the voice and stays centered, even when the nearby fighters move.
                if (test != null) { left = right = test[i]; }
                else { left = left * volume / 100; right = right * volume / 100; }
                if (channels == 2)
                {
                    playback[2 * i] = (short)Math.Clamp(left, short.MinValue, short.MaxValue);
                    playback[2 * i + 1] = (short)Math.Clamp(right, short.MinValue, short.MaxValue);
                }
                else playback[i] = (short)Math.Clamp((left + right) / 2, short.MinValue, short.MaxValue);
            }
        }

        /// <summary>everything back from Windows; false: it still has a buffer or a device. Then nothing of it is freed, and it is tried again before the next call</summary>
        bool Release(int tries)
        {
            int size = sizeof(Head);
            if (_in != 0) waveInReset(_in);
            if (_out != 0) waveOutReset(_out);
            bool ins = true, outs = true;
            for (int i = 0; i < _with.Length; i++)
            {
                if (!_with[i]) continue;
                int said = StillPlaying;
                for (int t = 0; t < tries && said == StillPlaying; t++) { said = i < Buffers ? waveInUnprepareHeader(_in, At(i), size) : waveOutUnprepareHeader(_out, At(i), size); if (said == StillPlaying && t + 1 < tries) Thread.Sleep(20); }
                if (said == 0) _with[i] = false; else if (i < Buffers) ins = false; else outs = false;
            }
            if (_in != 0 && ins && waveInClose(_in) == 0) _in = 0;
            if (_out != 0 && outs && waveOutClose(_out) == 0) _out = 0;
            if (_in != 0 || _out != 0 || !ins || !outs) return false;
            if (_memory != 0) { Marshal.FreeHGlobal(_memory); _memory = 0; }
            return true;
        }

        public void Dispose()
        {
            _end = true;
            _wake.Set();
            if (_thread.Join(3000) && _free) _wake.Dispose(); else lock (_held) _held.Add(this);   // (else Windows can still set that event or write to that memory)
        }
    }
}
