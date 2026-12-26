// SPDX-License-Identifier: GPL-3.0-or-later
// The memory shared with route\tv.c, which draws the TV inside the game's own picture.
#nullable enable
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    /// <summary>X, Y: its middle, from the middle of a screen of 1920 x 1080, up is more</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct TvSprite
    {
        public float FromX, FromY, FromWide, FromHigh, ToX, ToY, ToWide, ToHigh;
        public uint At, Ms, Swing, Colour;
        public int Image;      // -1 plain, 0 the moving picture, 1.. the still ones
        public float FromAlpha, ToAlpha;
    }

    sealed unsafe class TvLink : IDisposable
    {
        public const int Wide = 640, High = 360, StillWide = 768, StillHigh = 432, Stills = 2, Sprites = 8;
        internal const int Head = 64, One = 60, Frames = Head + Sprites * One, Frame = 16 + Wide * High * 4, StillsAt = Frames + 2 * Frame, Still = 16 + StillWide * StillHigh * 4, Seconds = StillsAt + Stills * Still, Size = Seconds + 2 * Frame;
        readonly object _gate = new();   // (the pictures come from another thread than the rest)
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        byte* _at;
        int _process, _gen;
        public int Gen => Volatile.Read(ref _gen);
        long _again;

        public bool Attach(int process)
        {
            lock (_gate)
            {
                if (process != _process) { Shut(); _process = process; _again = 0; }
                if (_at != null) return true;
                if (process == 0 || Environment.TickCount64 < _again) return false;
                _again = Environment.TickCount64 + 2000;
                try
                {
                    _file = MemoryMappedFile.OpenExisting("Local\\osf_tv_" + process, MemoryMappedFileRights.ReadWrite);
                    _view = _file.CreateViewAccessor(0, Size);
                    if (_view.ReadInt32(0) != 0x3154534F) { Shut(); return false; }   // "OST1"
                    _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _at);
                    _at += _view.PointerOffset;
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Shut(); return false; }
            }
        }

        int Get(int at) { lock (_gate) return _at == null ? 0 : Volatile.Read(ref *(int*)(_at + at)); }
        void Put(int at, int value) => Volatile.Write(ref *(int*)(_at + at), value);
        /// <summary>how many of the pictures the game made, what one cost it, and how often it wants one at the most</summary>
        public (int Taken, int CostUs, int EveryMs) Told => (Get(24), Get(28), Math.Clamp(Get(32), 33, 1000));

        public void Beat() { lock (_gate) if (_at != null) Put(8, Environment.TickCount); }
        public void On(bool on) { lock (_gate) if (_at != null) { Put(8, Environment.TickCount); if (!on) { _gen++; Put(20, 0); Put(56, 0); } Put(4, on ? 1 : 0); } }

        /// <summary>how loud the game is on this PC, in hundredths of what its own options say: its music, and all of it. Said again within 3 seconds, or it is whole again</summary>
        public void Loud(int music, int game) { lock (_gate) if (_at != null) { Put(44, music); Put(48, game); Put(40, Environment.TickCount | 1); } }

        public void Show(ReadOnlySpan<TvSprite> all)
        {
            lock (_gate)
            {
                if (_at == null) return;
                int n = Math.Min(all.Length, Sprites), turn = *(int*)(_at + 12) & ~1;
                Put(12, turn + 1);
                Thread.MemoryBarrier();
                for (int i = 0; i < n; i++) ((TvSprite*)(_at + Head))[i] = all[i];
                Put(16, n);
                Thread.MemoryBarrier();
                Put(12, turn + 2);
            }
        }

        /// <summary>the next picture of the moving ones; one of another shape or size is fitted in, with black beside it</summary>
        /// <param name="which">0, or 1: the second of two channels at once (image Stills + 1)</param>
        /// <param name="gen">optional generation guard for film 1 to reject stale frames after OneFilm/On(false)</param>
        public void Film(TvPicture p, int which = 0, int gen = -1)
        {
            int newest = which == 0 ? 20 : 56, frames = which == 0 ? Frames : Seconds;
            if (p.Wide is < 1 or > 8192 || p.High is < 1 or > 8192 || p.Bgra.Length < (long)p.Wide * p.High * 4) return;
            lock (_gate)
            {
                if (_at == null) return;
                if (which == 1 && gen >= 0 && gen != _gen) return;
                int place = *(int*)(_at + newest) == 1 ? 1 : 0;   // (never the one that is the newest)
                byte* f = _at + frames + place * Frame;
                int turn = *(int*)f & ~1;
                Volatile.Write(ref *(int*)f, turn + 1);
                Thread.MemoryBarrier();
                bool small = p.Wide <= Wide && p.High <= High && Math.Abs(p.Wide * 9 - p.High * 16) <= 16;
                *(int*)(f + 4) = small ? p.Wide : Wide; *(int*)(f + 8) = small ? p.High : High;
                fixed (byte* from = p.Bgra)
                    if (small) Copy((uint*)from, (uint*)(f + 16), p.Wide * p.High); else Fit((uint*)from, p.Wide, p.High, (uint*)(f + 16));
                Thread.MemoryBarrier();
                Volatile.Write(ref *(int*)f, turn + 2);
                Put(newest, place + 1);
            }
        }
        /// <summary>there is one channel only, again</summary>
        public void OneFilm() { lock (_gate) { _gen++; if (_at != null) Put(56, 0); } }
        static void Copy(uint* a, uint* b, int n) { for (int i = 0; i < n; i++) b[i] = Turned(a[i]); }
        static uint Turned(uint c) => 0xff000000u | (c & 0xff00) | (c >> 16 & 255) | (c & 255) << 16;

        static void Fit(uint* from, int w, int h, uint* to)
        {
            new Span<uint>(to, Wide * High).Fill(0xff000000);
            float k = Math.Min((float)Wide / w, (float)High / h);
            int tw = Math.Clamp((int)(w * k + .5f), 1, Wide), th = Math.Clamp((int)(h * k + .5f), 1, High), left = (Wide - tw) / 2, top = (High - th) / 2;
            if (w == 2 * tw && h == 2 * th)
            {   // (exactly half, as from 1280 x 720: the mean of four)
                for (int y = 0; y < th; y++)
                {
                    uint* a = from + 2 * y * w, b = a + w, o = to + (top + y) * Wide + left;
                    for (int x = 0; x < tw; x++, a += 2, b += 2) *o++ = Turned(Mean(Mean(a[0], a[1]), Mean(b[0], b[1])));
                }
                return;
            }
            int sx = (int)(((long)w << 16) / tw), sy = (int)(((long)h << 16) / th);
            for (int y = 0; y < th; y++)
            {
                int py = Math.Clamp((int)((y + .5f) * sy) - 32768, 0, (h - 1) << 16), fy = py >> 8 & 255;
                uint* a = from + (py >> 16) * w, b = (py >> 16) + 1 < h ? a + w : a, o = to + (top + y) * Wide + left;
                for (int x = 0; x < tw; x++)
                {
                    int px = Math.Clamp((int)((x + .5f) * sx) - 32768, 0, (w - 1) << 16), i = px >> 16, j = i + 1 < w ? i + 1 : i, fx = px >> 8 & 255;
                    *o++ = Turned(Mix(Mix(a[i], a[j], fx), Mix(b[i], b[j], fx), fy));
                }
            }
        }
        static uint Mean(uint a, uint b) => (a & b) + (((a ^ b) & 0xfefefefe) >> 1);
        static uint Mix(uint a, uint b, int t)
        {
            uint u = (uint)t, v = 256 - u;
            return ((a & 0xff00ff) * v + (b & 0xff00ff) * u >> 8 & 0xff00ff) | ((a >> 8 & 0xff00ff) * v + (b >> 8 & 0xff00ff) * u & 0xff00ff00);
        }

        /// <summary>a still picture with alpha, 1 or 2</summary>
        public void Picture(int which, Bitmap b)
        {
            if (which is < 1 or > Stills || b.Width > StillWide || b.Height > StillHigh) return;
            lock (_gate)
            {
                if (_at == null) return;
                byte* f = _at + StillsAt + (which - 1) * Still;
                int turn = *(int*)f & ~1;
                Volatile.Write(ref *(int*)f, turn + 1);
                Thread.MemoryBarrier();
                *(int*)(f + 4) = b.Width; *(int*)(f + 8) = b.Height;
                var bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < b.Height; y++)
                {
                    uint* a = (uint*)(bits.Scan0 + y * bits.Stride), o = (uint*)(f + 16) + y * b.Width;
                    for (int x = 0; x < b.Width; x++) o[x] = (Turned(a[x]) & 0xffffff) | (a[x] & 0xff000000);
                }
                b.UnlockBits(bits);
                Thread.MemoryBarrier();
                Volatile.Write(ref *(int*)f, turn + 2);
            }
        }

        void Shut()
        {
            if (_at != null) { try { Put(4, 0); } finally { _view!.SafeMemoryMappedViewHandle.ReleasePointer(); _at = null; } }
            _view?.Dispose(); _file?.Dispose(); _view = null; _file = null;
        }
        public void Dispose() { lock (_gate) { Shut(); _process = 0; } }
    }
}
