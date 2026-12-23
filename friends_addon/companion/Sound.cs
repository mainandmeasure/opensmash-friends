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
        static byte[]? _own;
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string? file, nint module, uint flags);
        [DllImport("winmm.dll", EntryPoint = "PlaySound")] static extern bool PlayBytes(nint data, nint module, uint flags);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int mciSendString(string command, StringBuilder? answer, int size, nint window);
        static nint _pinned;

        /// <summary>the player's own notify.wav or notify.mp3 in the friends' folder, else the one that came with Friends</summary>
        public static void Play()
        {
            string wav = Path.Combine(FriendsPlace.Folder, "notify.wav"), mp3 = Path.Combine(FriendsPlace.Folder, "notify.mp3");
            if (File.Exists(wav) && PlaySound(wav, 0, 0x20000 | 1 | 2)) return;   // FILENAME, ASYNC, NODEFAULT
            if (File.Exists(mp3))
            {
                mciSendString("close osfchime", null, 0, 0);
                if (mciSendString("open \"" + mp3 + "\" type mpegvideo alias osfchime", null, 0, 0) == 0 && mciSendString("play osfchime", null, 0, 0) == 0) return;
            }
            if (_pinned == 0)
            {
                using var s = typeof(Chime).Assembly.GetManifestResourceStream("notify.wav")!;
                _own = new byte[s.Length];
                s.ReadExactly(_own);
                _pinned = Marshal.AllocHGlobal(_own.Length);   // (Windows reads it while it plays)
                Marshal.Copy(_own, 0, _pinned, _own.Length);
            }
            PlayBytes(_pinned, 0, 4 | 1 | 2);   // MEMORY
        }
    }

    /// <summary>one call's sound, on a thread of its own. The microphone is open only while this lives.</summary>
    sealed unsafe class Voice : IDisposable
    {
        const int Buffers = 4, Bytes = VoiceCodec.Samples * 2;
        readonly Action<byte[]> _send;
        readonly VoiceQueue _queue = new();
        readonly AutoResetEvent _wake = new(false);
        readonly Thread _thread;
        nint _in, _out, _memory;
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

        public bool HasMicrophone => _in != 0 && !_lost;
        /// <summary>it worked in this call, and does not any more</summary>
        public bool MicrophoneLost => _lost && _heardMe;

        Voice(Action<byte[]> send, bool made)
        {
            _send = send;
            if (!made)
            {
                var f = new Format { Tag = 1, Channels = 1, Rate = VoiceCodec.Rate, PerSecond = VoiceCodec.Rate * 2, Align = 2, Bits = 16 };
                nint wake = _wake.SafeWaitHandle.DangerousGetHandle();
                if (waveOutOpen(out _out, uint.MaxValue, f, wake, 0, 0x50000) != 0) _out = 0;   // (Windows' default devices; it tells by the event)
                if (waveInOpen(out _in, uint.MaxValue, f, wake, 0, 0x50000) != 0) _in = 0;
            }
            _thread = new Thread(made ? Tone : Work) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "voice" };
        }

        /// <summary>null: this PC has neither a microphone nor speakers. made: a tone in place of a microphone, nothing is heard (tests)</summary>
        public static Voice? Open(Action<byte[]> send, bool made)
        {
            lock (_held) foreach (var old in _held.ToList()) if (!old._thread.IsAlive && old.Release(1)) { old._wake.Dispose(); _held.Remove(old); }
            var v = new Voice(send, made);
            if (!made && v._in == 0 && v._out == 0) { v._wake.Dispose(); return null; }
            v._thread.Start();
            v._begun.Wait(2000);   // (then it is known whether the microphone really records)
            if (!made && !v.HasMicrophone && v._out == 0) { v.Dispose(); return null; }
            return v;
        }

        public void Heard(byte[] packet) { if (VoiceCodec.Unpack(packet, out ushort n, out var pcm) && pcm != null) _queue.Put(n, pcm); }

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
            ushort n = 0; int index = 0; double at = 0;
            var pcm = new short[VoiceCodec.Samples];
            _begun.Set();
            while (!_end)
            {
                for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(6000 * Math.Sin(at += 2 * Math.PI * 440 / VoiceCodec.Rate));
                _send(_muted ? VoiceCodec.Quiet(n++) : VoiceCodec.Pack(n++, pcm, ref index));
                _queue.Take();
                _wake.WaitOne(20);
            }
            _free = true;
        }

        void Work()
        {
            int size = sizeof(Head), each = size + Bytes;
            _memory = Marshal.AllocHGlobal(2 * Buffers * each);
            new Span<byte>((void*)_memory, 2 * Buffers * each).Clear();
            Head* At(int i) => (Head*)(_memory + i * each);
            var ready = _with = new bool[2 * Buffers];   // prepared: Windows may have it
            int recording = 0;
            try
            {
            for (int i = 0; i < 2 * Buffers; i++)
            {
                var b = At(i);
                b->Data = (nint)b + size; b->Length = Bytes;
                if (i < Buffers) { if (_in != 0) { ready[i] = waveInPrepareHeader(_in, b, size) == 0; if (ready[i] && waveInAddBuffer(_in, b, size) == 0) recording++; } }
                else if (_out != 0) { ready[i] = waveOutPrepareHeader(_out, b, size) == 0; if (ready[i]) b->Flags |= 1; }   // (done: free to be filled)
            }
            if (_in != 0 && (recording < Buffers || waveInStart(_in) != 0)) _lost = true;   // (opened, but nothing would ever be recorded)
            _begun.Set();
            ushort n = 0; int index = 0, open = 0, quiet = 0, nextIn = 0, nextOut = Buffers;
            double floor = 200;
            var pcm = new short[VoiceCodec.Samples];
            long said = Environment.TickCount64;
            while (!_end)
            {
                _wake.WaitOne(100);
                while (_in != 0 && !_lost && !_end && (At(nextIn)->Flags & 1) != 0)
                {
                    var b = At(nextIn);
                    int got = Take(new ReadOnlySpan<byte>((void*)b->Data, Bytes), b->Recorded, pcm);
                    b->Flags &= ~1u; b->Recorded = 0;
                    if (got > 0) _heardMe = true;
                    if (waveInAddBuffer(_in, b, size) != 0) { _lost = true; break; }
                    nextIn = (nextIn + 1) % Buffers;
                    if (_muted) _skip = Buffers + 1; else if (_skip > 0) _skip--;
                    if (got == 0) continue;   // (it came back empty: nothing was said, and nothing is known of the room's noise)
                    // only speech goes out: louder than the room's own noise, and a moment after it
                    double sum = 0;
                    foreach (short v in pcm) sum += (double)v * v;
                    double loud = Math.Sqrt(sum / pcm.Length);
                    floor = loud < floor ? floor * .9 + loud * .1 : Math.Min(floor * 1.002 + .05, 1500);
                    if (loud > Math.Max(180, floor * 2.5)) open = 20; else if (open > 0) open--;
                    if (open > 0 && !_muted && _skip == 0) { _send(VoiceCodec.Pack(n++, pcm, ref index)); quiet = 0; said = Environment.TickCount64; }
                    else if (quiet++ == 0) n += 1;
                }
                if (Environment.TickCount64 - said > 1000) { _send(VoiceCodec.Quiet(n++)); said = Environment.TickCount64; }
                while (_out != 0 && !_end && (At(nextOut)->Flags & 1) != 0)
                {
                    var b = At(nextOut);
                    var sound = _queue.Take();
                    if (sound != null) Marshal.Copy(sound, 0, b->Data, sound.Length); else new Span<byte>((void*)b->Data, Bytes).Clear();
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

        /// <summary>everything back from Windows; false: it still has a buffer or a device. Then nothing of it is freed, and it is tried again before the next call</summary>
        bool Release(int tries)
        {
            int size = sizeof(Head), each = size + Bytes;
            Head* At(int i) => (Head*)(_memory + i * each);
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
