// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    interface ITvOutput : IDisposable { void Write(short[] samples); }

    // Three 20 ms buffers at most. No mixer or device volume changes.
    sealed unsafe class VideoOutput : ITvOutput
    {
        [StructLayout(LayoutKind.Sequential)] struct Header
        {
            public nint Data;
            public uint Length, Recorded;
            public nint User;
            public uint Flags, Loops;
            public nint Next, Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out nint device, int which, ref ShareSound.Format format, nint callback, nint user, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint device, Header* header, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(nint device, Header* header, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(nint device);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint device, Header* header, int size);
        [DllImport("winmm.dll")] static extern int waveOutClose(nint device);
        nint _device;
        readonly nint[] _buffers = new nint[3];
        int _next;

        public VideoOutput()
        {
            var format = new ShareSound.Format(1);
            if (waveOutOpen(out _device, -1, ref format, 0, 0, 0) != 0) throw new VideoException("TV output", -1);
            for (int i = 0; i < _buffers.Length; i++)
            {
                var h = (Header*)Marshal.AllocHGlobal(sizeof(Header) + VideoSound.Frames * 2);
                *h = new Header { Data = (nint)(h + 1), Length = VideoSound.Frames * 2 };
                if (waveOutPrepareHeader(_device, h, sizeof(Header)) != 0)
                { Marshal.FreeHGlobal((nint)h); Dispose(); throw new VideoException("TV buffer", -1); }
                h->Flags |= 1;
                _buffers[i] = (nint)h;
            }
        }

        public void Write(short[] samples)
        {
            var h = (Header*)_buffers[_next];
            if ((h->Flags & 1) == 0 || samples.Length != VideoSound.Frames) return;
            Marshal.Copy(samples, 0, h->Data, samples.Length);
            if (waveOutWrite(_device, h, sizeof(Header)) != 0) throw new VideoException("TV write", -1);
            _next = (_next + 1) % _buffers.Length;
        }

        public void Dispose()
        {
            if (_device == 0) return;
            waveOutReset(_device);
            foreach (var p in _buffers)
                if (p != 0 && waveOutUnprepareHeader(_device, (Header*)p, sizeof(Header)) == 0) Marshal.FreeHGlobal(p);
            waveOutClose(_device); _device = 0;
        }
    }

    sealed record VideoTrack(VideoFrame[] Pictures, byte[][] Sound);

    sealed class SoundTail
    {
        readonly Queue<byte[]> _all = new();
        public void Clear() { lock (_all) _all.Clear(); }
        public void Add(byte[] p)
        {
            lock (_all)
            {
                if (_all.Count >= 1000) _all.Dequeue();
                _all.Enqueue(p);
            }
        }
        public byte[][] Finish(VideoFrame[] frames)
        {
            lock (_all)
            {
                var kept = frames.Length == 0 ? [] : _all.Where(p => VideoSound.Time(p) >= frames[0].Ms &&
                    VideoSound.Time(p) <= frames[^1].Ms + 33L).OrderBy(p => VideoSound.Time(p)).ToArray();
                _all.Clear();
                return kept;
            }
        }
    }

    // One origin for picture and sound. Late sound is discarded, never played twice.
    sealed class VideoPlayer(Func<int> volume, Func<ITvOutput> open, Func<bool> allowed) : IDisposable
    {
        readonly SortedDictionary<uint, byte[]> _pending = new();
        long _origin = long.MinValue, _last = -1, _pictureAt;
        volatile bool _stop;
        volatile Thread? _thread;
        public void Put(byte[] packet)
        {
            lock (_pending)
            {
                uint ms = VideoSound.Time(packet);
                if (_stop || ms <= _last || _pending.Count >= 32 || _origin != long.MinValue &&
                    Math.Abs(_origin + ms - Environment.TickCount64) > 700) return;
                _pending.TryAdd(ms, packet);
            }
        }

        public long Picture(uint ms)
        {
            long now = Environment.TickCount64;
            bool start = !_stop && _thread == null && allowed();
            lock (_pending)
            {
                if (_origin == long.MinValue || _origin + ms - now is < -65 or > 150)
                {
                    _origin = now + 65 - ms;
                    if (ms < _last - 650) _last = -1;
                    foreach (uint key in _pending.Keys.Where(t => Math.Abs((long)t - ms) > 650).ToArray()) _pending.Remove(key);
                }
                _pictureAt = now;
                if (start && !_stop && _thread == null)
                    (_thread = new Thread(Play) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "TV playback" }).Start();
                return _origin + ms;
            }
        }

        void Play()
        {
            ITvOutput? output = null;
            long next = 0;
            try
            {
                while (!_stop && allowed())
                {
                    long now = Environment.TickCount64;
                    byte[]? packet = null;
                    bool fadeIn = false, fadeOut = false;
                    lock (_pending)
                    {
                        while (_pending.Count > 0 && now >= next && now - _pictureAt < 700)
                        {
                            var (ms, p) = _pending.First();
                            long due = _origin + ms - 30;
                            if (due > now) break;
                            _pending.Remove(ms);
                            if (due < now - 60 || ms <= _last) continue;
                            // Ease both edges of a missing packet to silence.
                            fadeIn = _last < 0 || ms - _last > 25;
                            fadeOut = _pending.Count == 0 || _pending.First().Key - ms > 25;
                            _last = ms; next = Math.Max(now + 12, due + 20); packet = p; break;
                        }
                    }
                    if (packet == null) { Thread.Sleep(4); continue; }
                    int level = Math.Clamp(volume(), 0, 50);
                    if (level == 0 || VideoSound.Decode(packet) is not { } pcm) continue;
                    for (int i = 0; i < pcm.Length; i++)
                    {
                        int gain = fadeIn && i < 96 ? i : fadeOut && i >= pcm.Length - 96 ? pcm.Length - 1 - i : 96;
                        pcm[i] = (short)(pcm[i] * level * gain / 9600);
                    }
                    output ??= open();
                    if (!_stop && allowed()) output.Write(pcm);
                }
            }
            catch (Exception e) when (e is VideoException or DllNotFoundException or EntryPointNotFoundException) { }
            finally { output?.Dispose(); if (!_stop && !allowed()) _thread = null; }
        }
        public void Dispose() => _stop = true;
    }
}
