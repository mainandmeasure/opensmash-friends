// SPDX-License-Identifier: GPL-3.0-or-later
// The few calls into Direct3D, Windows Graphics Capture and Media Foundation that VideoGrab.cs and VideoCoder.cs need, by their
// numbers in the interfaces (Windows SDK 10.0.26100): no package is needed for them.
#nullable enable
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    sealed class VideoException : Exception { public VideoException(string what, int code) : base($"{what}: 0x{code:X8}") => HResult = code; }

    static unsafe class Com
    {
        public static void Ok(int code, string what) { if (code < 0) throw new VideoException(what, code); }
        public static void Free(ref nint p) { nint was = p; p = 0; if (was != 0) Marshal.Release(was); }
        public static nint As(nint p, in Guid id) => p != 0 && Marshal.QueryInterface(p, in id, out nint other) >= 0 ? other : 0;
        public static void* Slot(nint p, int number) => (*(void***)p)[number];

        // ---- Media Foundation's attributes
        public static void Set(nint p, in Guid key, uint value) { fixed (Guid* k = &key) Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(p, 21))(p, k, value), "attribute"); }
        public static void Set(nint p, in Guid key, ulong value) { fixed (Guid* k = &key) Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(p, 22))(p, k, value), "attribute"); }
        public static void Set(nint p, in Guid key, in Guid value) { fixed (Guid* k = &key, v = &value) Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(p, 24))(p, k, v), "attribute"); }
        public static void Set(nint p, in Guid key, byte[] value) { fixed (Guid* k = &key) fixed (byte* v = value) Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, byte*, int, int>)Slot(p, 26))(p, k, v, value.Length), "attribute"); }
        public static uint Get(nint p, in Guid key, uint other) { uint v; fixed (Guid* k = &key) return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(p, 7))(p, k, &v) >= 0 ? v : other; }
        public static ulong Get64(nint p, in Guid key) { ulong v; fixed (Guid* k = &key) return ((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(p, 8))(p, k, &v) >= 0 ? v : 0; }
        public static Guid GetId(nint p, in Guid key) { Guid v; fixed (Guid* k = &key) return ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(p, 10))(p, k, &v) >= 0 ? v : default; }
        public static byte[] Blob(nint p, in Guid key)
        {
            fixed (Guid* k = &key)
            {
                int size;
                if (((delegate* unmanaged[Stdcall]<nint, Guid*, int*, int>)Slot(p, 14))(p, k, &size) < 0 || size is <= 0 or > 4096) return Array.Empty<byte>();
                var b = new byte[size];
                fixed (byte* v = b) return ((delegate* unmanaged[Stdcall]<nint, Guid*, byte*, int, int*, int>)Slot(p, 15))(p, k, v, size, null) >= 0 ? b : Array.Empty<byte>();
            }
        }
        public static string Text(nint p, in Guid key)
        {
            char* v; int n;
            fixed (Guid* k = &key) if (((delegate* unmanaged[Stdcall]<nint, Guid*, char**, int*, int>)Slot(p, 13))(p, k, &v, &n) < 0) return "";
            string s = new(v, 0, n); Marshal.FreeCoTaskMem((nint)v); return s;
        }

        // ---- samples
        [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, int flags);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out nint sample);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out nint buffer);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out nint type);
        [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out nint attributes, int size);
        [DllImport("mfplat.dll")] public static extern int MFTEnumEx(Guid category, uint flags, in TypeInfo input, in TypeInfo output, out nint* found, out int count);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateSinkWriterFromURL(string file, nint stream, nint attributes, out nint writer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateSourceReaderFromURL(string file, nint attributes, out nint reader);
        [DllImport("ole32.dll")] public static extern int CoCreateInstance(in Guid type, nint outer, int where, in Guid id, out nint made);
        [DllImport("ole32.dll")] public static extern int CoInitializeEx(nint reserved, int how);
        [StructLayout(LayoutKind.Sequential)] public struct TypeInfo { public Guid Major, Sub; }

        static readonly Lazy<bool> _ready = new(() => MFStartup(0x20070, 1) >= 0);   // (1: nothing about the network)
        /// <summary>false: this Windows has no Media Foundation (its "N" editions)</summary>
        public static bool Ready { get { try { return _ready.Value; } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; } } }

        public static nint Sample(ReadOnlySpan<byte> data, long time, long length)
        {
            Ok(MFCreateSample(out nint s), "sample");
            nint b = 0;
            try
            {
                Ok(MFCreateMemoryBuffer(data.Length, out b), "buffer");
                byte* p;
                Ok(((delegate* unmanaged[Stdcall]<nint, byte**, int*, int*, int>)Slot(b, 3))(b, &p, null, null), "lock");
                data.CopyTo(new Span<byte>(p, data.Length));
                ((delegate* unmanaged[Stdcall]<nint, int>)Slot(b, 4))(b);
                ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(b, 6))(b, data.Length);
                Ok(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(s, 42))(s, b), "add");
                ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(s, 36))(s, time);
                ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(s, 38))(s, length);
                return s;
            }
            catch { Free(ref s); throw; }
            finally { Free(ref b); }
        }
        /// <summary>an empty one that a transform fills</summary>
        public static nint Room(int size)
        {
            Ok(MFCreateSample(out nint s), "sample");
            if (MFCreateMemoryBuffer(size, out nint b) < 0) { Free(ref s); throw new OutOfMemoryException(); }
            ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(s, 42))(s, b);
            Free(ref b);
            return s;
        }
        public static long Time(nint sample) { long t; return ((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(sample, 35))(sample, &t) >= 0 ? t : 0; }
        public delegate void Bytes(ReadOnlySpan<byte> data);
        public static void Read(nint sample, Bytes with)
        {
            nint b;
            Ok(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, 41))(sample, &b), "contiguous");
            try
            {
                byte* p; int size;
                Ok(((delegate* unmanaged[Stdcall]<nint, byte**, int*, int*, int>)Slot(b, 3))(b, &p, null, &size), "lock");
                try { with(new ReadOnlySpan<byte>(p, size)); } finally { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(b, 4))(b); }
            }
            finally { Free(ref b); }
        }

        /// <summary>a video type; sub: its kind</summary>
        public static nint Type(in Guid sub, int wide, int high, int fps, int bits = 0)
        {
            Ok(MFCreateMediaType(out nint t), "type");
            Set(t, Major, Video); Set(t, Sub, sub);
            Set(t, FrameSize, (ulong)(uint)wide << 32 | (uint)high);
            Set(t, FrameRate, (ulong)(uint)fps << 32 | 1);
            Set(t, Aspect, 1UL << 32 | 1);
            Set(t, Interlace, 2);
            if (bits > 0) Set(t, Bitrate, (uint)bits);
            return t;
        }

        public static readonly Guid
            Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            Aspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            Bitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
            Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), Aperture = new("d7388766-18fe-48c6-a177-ee894867c8c4"),
            Sequence = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3"), LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"),
            CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a"), Async = new("f81a699a-649a-497d-8c73-29f8fed6ad7a"),
            AsyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207"), FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3"),
            Video = new("73646976-0000-0010-8000-00aa00389b71"), H264 = new("34363248-0000-0010-8000-00aa00389b71"), Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    }
}
