// SPDX-License-Identifier: GPL-3.0-or-later
// The Arena TV's pictures as H.264, by Windows' own Media Foundation: the graphics card's encoder where there is one, Windows'
// software one else. Small, 30 a second, a whole picture every 2 s and whenever a watcher needs one.
#nullable enable
using System.IO;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    unsafe class Transform : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct Out { public uint Id; public nint Sample; public uint Status; public nint Events; }
        [StructLayout(LayoutKind.Sequential)] struct Info { public uint Flags, Size, Align; }
        public const int NeedMore = unchecked((int)0xC00D6D72), Changed = unchecked((int)0xC00D6D61), NotNow = unchecked((int)0xC00D36B5);
        protected nint It;
        uint _in, _out;
        bool _makes; int _room;

        protected void Streams() { uint a, b; if (((delegate* unmanaged[Stdcall]<nint, uint, uint*, uint, uint*, int>)Com.Slot(It, 5))(It, 1, &a, 1, &b) >= 0) (_in, _out) = (a, b); }
        protected nint Attributes() { nint a; return ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(It, 8))(It, &a) >= 0 ? a : 0; }
        protected int Type(bool input, nint type) => ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Com.Slot(It, input ? 15 : 16))(It, input ? _in : _out, type, 0);
        protected nint Available(int i) { nint t; return ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Com.Slot(It, 14))(It, _out, (uint)i, &t) >= 0 ? t : 0; }
        protected nint Current() { nint t; return ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Slot(It, 18))(It, _out, &t) >= 0 ? t : 0; }
        protected void Room() { Info i; Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, Info*, int>)Com.Slot(It, 7))(It, _out, &i), "output"); (_makes, _room) = ((i.Flags & 0x300) != 0, (int)Math.Clamp(i.Size, 1u << 16, 8u << 20)); }
        protected int Say(uint message) => ((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Com.Slot(It, 23))(It, message, 0);
        protected int Put(nint sample) => ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Com.Slot(It, 24))(It, _in, sample, 0);
        protected int Take(out nint sample)
        {
            var o = new Out { Id = _out, Sample = _makes ? 0 : Com.Room(_room) };
            uint status;
            int code = ((delegate* unmanaged[Stdcall]<nint, uint, uint, Out*, uint*, int>)Com.Slot(It, 25))(It, 0, 1, &o, &status);
            Com.Free(ref o.Events);
            if (code < 0) Com.Free(ref o.Sample);
            sample = o.Sample;
            return code;
        }
        public virtual void Dispose() => Com.Free(ref It);
    }

    sealed unsafe class VideoEncoder : Transform
    {
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct Variant { [FieldOffset(0)] public ushort Kind; [FieldOffset(8)] public uint Value; }
        static readonly Guid Category = new("f79eac7d-e545-4387-bdee-d647d7bde42a"), IsTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d"), IsGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d"),
            IsCodec = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), RateMode = new("1c0608e9-370c-4710-8a58-cb6181c42423"), MeanRate = new("f7222374-2144-4815-b550-a37f8e12ee52"),
            Gop = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"), Between = new("8d390aac-dc5c-4200-b57f-814d04babab2"), WholeNow = new("398c1b98-8353-475a-9ef2-8f265d260345");
        public const int Fps = 30;

        nint _codec, _events, _activate;
        int _credit;
        byte[] _head = Array.Empty<byte>();
        readonly int _wide, _high;
        public string Name { get; private set; } = "";
        public bool Hardware { get; private set; }
        public int Rate { get; private set; }

        VideoEncoder(int wide, int high) => (_wide, _high) = (wide, high);

        /// <summary>the first that works; null: this PC has none</summary>
        public static VideoEncoder? Open(int wide, int high, int rate, bool hardware = true)
        {
            if (!Com.Ready) return null;
            var takes = new Com.TypeInfo { Major = Com.Video, Sub = Com.Nv12 }; var gives = new Com.TypeInfo { Major = Com.Video, Sub = Com.H264 };
            foreach (uint flags in hardware ? new uint[] { 0x44, 0x41 } : new uint[] { 0x41 })   // (4: the graphics card's, 1: Windows' own, 0x40: best first)
            {
                if (Com.MFTEnumEx(Category, flags, takes, gives, out nint* found, out int count) < 0) continue;
                VideoEncoder? works = null;
                for (int i = 0; i < count; i++)
                {
                    if (works == null)
                    {
                        var e = new VideoEncoder(wide, high) { Hardware = flags == 0x44 };
                        try { e.Begin(found[i], rate); works = e; continue; }   // (it keeps the activation object)
                        catch (Exception x) when (x is VideoException or OutOfMemoryException) { e._activate = 0; e.Dispose(); }
                    }
                    Marshal.Release(found[i]);
                }
                Marshal.FreeCoTaskMem((nint)found);
                if (works != null) return works;
            }
            return null;
        }

        void Begin(nint activate, int rate)
        {
            _activate = activate;
            Name = Com.Text(activate, Com.FriendlyName);
            nint it;
            fixed (Guid* id = &IsTransform) Com.Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Com.Slot(activate, 33))(activate, id, &it), "activate");
            It = it;
            Streams();
            nint about = Attributes();
            if (about != 0)
            {
                if (Com.Get(about, Com.Async, 0) != 0) { Com.Set(about, Com.AsyncUnlock, 1u); _events = Com.As(It, IsGenerator); }
                Com.Free(ref about);
            }
            _codec = Com.As(It, IsCodec);
            Tell(RateMode, 0); Tell(MeanRate, (uint)rate); Tell(Gop, 2 * Fps); Tell(Between, 0); Tell(Com.LowLatency, 1, true);
            nint t = Com.Type(Com.H264, _wide, _high, Fps, rate);
            try { Com.Set(t, Com.Profile, 77u); Com.Ok(Type(false, t), "output type"); } finally { Com.Free(ref t); }
            t = Com.Type(Com.Nv12, _wide, _high, Fps);
            try { Com.Ok(Type(true, t), "input type"); } finally { Com.Free(ref t); }
            Rate = rate;
            Room();
            Com.Ok(Say(0x10000000), "begin"); Com.Ok(Say(0x10000003), "start");
            if (_events != 0) { for (int i = 0; i < 200 && _credit == 0; i++) { Events(null); if (_credit == 0) Thread.Sleep(5); } if (_credit == 0) throw new VideoException("no input wanted", -1); }
        }

        bool Tell(in Guid what, uint value, bool yes = false)
        {
            if (_codec == 0) return false;
            var v = new Variant { Kind = (ushort)(yes ? 11 : 19), Value = yes ? 0xffff : value };
            fixed (Guid* id = &what) return ((delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)Com.Slot(_codec, 9))(_codec, id, &v) >= 0;
        }
        /// <summary>false: this encoder cannot change it while it runs</summary>
        public bool SetRate(int rate) { if (rate == Rate) return true; if (!Tell(MeanRate, (uint)rate)) return false; Rate = rate; return true; }

        /// <summary>one picture in; what is ready comes out, perhaps from the picture before. A picture the encoder has no room for is left out</summary>
        public void Encode(ReadOnlySpan<byte> nv12, uint ms, bool key, List<VideoFrame> ready)
        {
            if (nv12.Length != _wide * _high * 3 / 2) throw new ArgumentException("size");
            if (_events != 0) { Events(ready); if (_credit == 0) return; }
            if (key) Tell(WholeNow, 1);
            nint s = Com.Sample(nv12, ms * 10000L, 10_000_000 / Fps);
            try
            {
                int code = Put(s);
                if (code == NotNow) { if (_events == 0) Drain(ready); return; }
                Com.Ok(code, "input");
            }
            finally { Com.Free(ref s); }
            if (_events != 0) { _credit--; Events(ready); } else Drain(ready);
        }
        public void Rest(List<VideoFrame> ready) { if (_events != 0) Events(ready); else Drain(ready); }

        void Drain(List<VideoFrame> ready) { while (One(ready)) { } }
        bool One(List<VideoFrame>? ready)
        {
            int code = Take(out nint s);
            if (code == NeedMore) return false;
            if (code == Changed) { nint t = Available(0); if (t != 0) { Type(false, t); Com.Free(ref t); } Room(); return _events == 0; }
            Com.Ok(code, "output");
            try
            {
                byte[] data = Array.Empty<byte>();
                Com.Read(s, b => data = b.ToArray());
                bool key = Com.Get(s, Com.CleanPoint, 0) != 0;
                if (key && !HasHead(data)) data = Head().Concat(data).ToArray();
                if (data.Length > 0) ready?.Add(new VideoFrame(data, key, (uint)(Com.Time(s) / 10000)));
            }
            finally { Com.Free(ref s); }
            return true;
        }
        static bool HasHead(byte[] d) { for (int at = VideoGuard.Start(d, 0); at >= 0; at = VideoGuard.Start(d, at + 3)) { int i = at + (d[at + 2] == 1 ? 3 : 4); if (i < d.Length && (d[i] & 31) == 7) return true; if (i < d.Length && (d[i] & 31) is 1 or 5) return false; } return false; }
        byte[] Head() { if (_head.Length == 0) { nint t = Current(); if (t != 0) { _head = Com.Blob(t, Com.Sequence); Com.Free(ref t); } } return _head; }

        void Events(List<VideoFrame>? ready)
        {
            for (int i = 0; i < 64; i++)
            {
                nint e; int kind;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Slot(_events, 3))(_events, 1, &e) < 0) return;   // (1: do not wait)
                int code = ((delegate* unmanaged[Stdcall]<nint, int*, int>)Com.Slot(e, 33))(e, &kind);
                Com.Free(ref e);
                if (code < 0) return;
                if (kind == 601) _credit++;
                else if (kind == 602) One(ready);
                else if (kind == 1) throw new VideoException("the encoder failed", -1);
            }
        }

        public override void Dispose()
        {
            if (It != 0) { Say(0x10000002); Say(0); }
            Com.Free(ref _codec); Com.Free(ref _events);
            base.Dispose();
            if (_activate != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_activate, 34))(_activate);
            Com.Free(ref _activate);
        }
    }

    /// <summary>H.264 back into a picture, blue green red alpha. Only what VideoGuard let through goes in</summary>
    sealed unsafe class VideoDecoder : Transform
    {
        static readonly Guid Kind = new("62ce7e72-4c71-4d20-b15d-452831a87d9d"), IsTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
        int _wide, _high, _stride, _rows;
        public int Wide => _wide;
        public int High => _high;
        public byte[] Pixels { get; private set; } = Array.Empty<byte>();

        public static VideoDecoder? Open()
        {
            if (!Com.Ready) return null;
            var d = new VideoDecoder();
            try { d.Begin(); return d; }
            catch (Exception e) when (e is VideoException or OutOfMemoryException) { d.Dispose(); return null; }
        }
        void Begin()
        {
            Com.Ok(Com.CoCreateInstance(Kind, 0, 1, IsTransform, out It), "decoder");
            Streams();
            nint about = Attributes();
            if (about != 0) { Com.Set(about, Com.LowLatency, 1u); Com.Free(ref about); }
            nint t = Com.Type(Com.H264, VideoGuard.Wide, VideoGuard.High, VideoEncoder.Fps);
            try { Com.Ok(Type(true, t), "input type"); } finally { Com.Free(ref t); }
            Choose();
            Com.Ok(Say(0x10000000), "begin"); Com.Ok(Say(0x10000003), "start");
        }
        void Choose()
        {
            for (int i = 0; i < 20; i++)
            {
                nint t = Available(i);
                if (t == 0) break;
                try
                {
                    if (Com.GetId(t, Com.Sub) != Com.Nv12) continue;
                    ulong size = Com.Get64(t, Com.FrameSize);
                    int w = (int)(size >> 32), h = (int)(uint)size;
                    if (w is <= 0 or > VideoGuard.Wide || h is <= 0 or > VideoGuard.High + 8) throw new VideoException("too large", -1);
                    Com.Ok(Type(false, t), "output type");
                    int stride = (int)Com.Get(t, Com.Stride, (uint)w);
                    (_wide, _high, _stride, _rows) = (w, h, Math.Max(stride, w), h);
                    var seen = Com.Blob(t, Com.Aperture);
                    if (seen.Length == 16 && BitConverter.ToInt32(seen, 8) is > 0 and var cw && cw <= w && BitConverter.ToInt32(seen, 12) is > 0 and var ch && ch <= h) (_wide, _high) = (cw, ch);
                    _wide &= ~1; _high &= ~1;
                    Room();
                    return;
                }
                finally { Com.Free(ref t); }
            }
            throw new VideoException("no picture", -1);
        }

        /// <summary>true: Pixels is a new picture</summary>
        public bool Decode(VideoFrame f)
        {
            bool made = false;
            nint s = Com.Sample(f.Data, f.Ms * 10000L, 10_000_000 / VideoEncoder.Fps);
            try { int code = Put(s); if (code == NotNow) { made = Drain(); code = Put(s); } Com.Ok(code, "input"); }
            finally { Com.Free(ref s); }
            return Drain() || made;
        }
        bool Drain()
        {
            bool made = false;
            for (int i = 0; i < 32; i++)
            {
                int code = Take(out nint s);
                if (code == NeedMore) return made;
                if (code == Changed) { Choose(); continue; }
                Com.Ok(code, "output");
                try { Com.Read(s, b => { if (b.Length >= _stride * _rows * 3 / 2) { if (Pixels.Length != _wide * _high * 4) Pixels = new byte[_wide * _high * 4]; ToBgra(b, _stride, _rows, _wide, _high, Pixels); made = true; } }); }
                finally { Com.Free(ref s); }
            }
            return made;
        }

        // (BT.709, 16 to 235, as VideoGrab.cs writes it)
        public static void ToBgra(ReadOnlySpan<byte> nv12, int stride, int rows, int wide, int high, byte[] to)
        {
            if (nv12.Length < stride * rows + stride * (high / 2) || to.Length < wide * high * 4) throw new ArgumentException("size");
            fixed (byte* from = nv12, into = to)
                for (int y = 0; y < high; y++)
                {
                    byte* l = from + y * stride, c = from + (rows + y / 2) * stride;
                    uint* o = (uint*)into + y * wide;
                    for (int x = 0; x < wide; x += 2)
                    {
                        int u = c[x] - 128, v = c[x + 1] - 128;
                        int r = 459 * v + 128, g = -55 * u - 136 * v + 128, b = 541 * u + 128;
                        for (int k = 0; k < 2; k++)
                        {
                            int a = 298 * (l[x + k] - 16);
                            int R = a + r >> 8, G = a + g >> 8, B = a + b >> 8;
                            if ((uint)R > 255) R = R < 0 ? 0 : 255;
                            if ((uint)G > 255) G = G < 0 ? 0 : 255;
                            if ((uint)B > 255) B = B < 0 ? 0 : 255;
                            o[x + k] = 0xff000000u | (uint)R << 16 | (uint)G << 8 | (uint)B;
                        }
                    }
                }
        }
    }

    /// <summary>a clip on this PC, an ordinary .mp4 that every player opens</summary>
    static unsafe class VideoClip
    {
        /// <summary>null: written; else why not</summary>
        public static string? Save(string file, IReadOnlyList<VideoFrame> frames, byte[][]? sound = null)
        {
            if (frames.Count < 2 || !frames[0].Key) return "There is nothing to save yet.";
            if (!Com.Ready) return "This Windows cannot save videos.";
            var (wide, high) = SizeOf(frames[0].Data, out var head);
            if (wide == 0) return "There is nothing to save yet.";
            string part = Path.Combine(Path.GetDirectoryName(file)!, ".part-" + Guid.NewGuid().ToString("N")[..8] + ".mp4");
            nint writer = 0, type = 0;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                Com.Ok(Com.MFCreateSinkWriterFromURL(part, 0, 0, out writer), "writer");
                type = Com.Type(Com.H264, wide, high, VideoEncoder.Fps, 1_000_000);
                Com.Set(type, Com.Sequence, head);
                uint stream;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Com.Slot(writer, 3))(writer, type, &stream), "stream");
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Com.Slot(writer, 4))(writer, stream, type, 0), "input");
                var audio = sound is { Length: > 0 } ? new VideoAac(writer, frames[0].Ms, sound) : null;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(writer, 5))(writer), "begin");
                for (int i = 0; i < frames.Count; i++)
                {
                    uint next = i + 1 < frames.Count ? frames[i + 1].Ms : frames[i].Ms + 33;
                    audio?.Until(writer, next);
                    nint s = Com.Sample(frames[i].Data, (frames[i].Ms - frames[0].Ms) * 10000L, Math.Max(1u, next - frames[i].Ms) * 10000L);
                    try { if (frames[i].Key) Com.Set(s, Com.CleanPoint, 1u); Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Com.Slot(writer, 6))(writer, stream, s), "write"); }
                    finally { Com.Free(ref s); }
                }
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(writer, 11))(writer), "end");
                Com.Free(ref writer);
                File.Move(part, file, true);
                return null;
            }
            catch (Exception e) when (e is VideoException or IOException or UnauthorizedAccessException or OutOfMemoryException) { return "The clip could not be saved."; }
            finally { Com.Free(ref type); Com.Free(ref writer); try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }

        /// <summary>the size, and the settings that stand before the first picture</summary>
        static (int, int) SizeOf(byte[] d, out byte[] head)
        {
            head = Array.Empty<byte>();
            (int, int) size = (0, 0);
            for (int at = VideoGuard.Start(d, 0); at >= 0;)
            {
                int from = at + (d[at + 2] == 1 ? 3 : 4), next = VideoGuard.Start(d, from), end = next < 0 ? d.Length : next;
                if (from >= d.Length) break;
                if ((d[from] & 31) == 7) size = VideoGuard.Size(d.AsSpan(from + 1, end - from - 1));
                if ((d[from] & 31) is 7 or 8) head = head.Concat(new byte[] { 0, 0, 0, 1 }).Concat(d[from..end]).ToArray();
                at = next;
            }
            return size;
        }

        /// <summary>a saved clip's pictures, still encoded; empty: not one of ours, or damaged</summary>
        public static List<VideoFrame> Load(string file)
        {
            var frames = new List<VideoFrame>();
            nint reader = 0, type = 0;
            try
            {
                if (!Com.Ready || new FileInfo(file) is not { Exists: true, Length: < 16 << 20 }) return frames;
                Com.Ok(Com.MFCreateSourceReaderFromURL(file, 0, out reader), "reader");
                const uint first = 0xFFFFFFFC;   // (the first video in it)
                nint t; Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Com.Slot(reader, 5))(reader, first, 0, &t), "type");
                type = t;
                if (Com.GetId(type, Com.Sub) != Com.H264) return frames;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Com.Slot(reader, 7))(reader, first, 0, type), "as it is");
                var head = Com.Blob(type, Com.Sequence);
                int size = 0;
                while (frames.Count < 60 * VideoEncoder.Fps && size < VideoTail.Most * 2)
                {
                    uint which, flags; long time; nint s;
                    Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Com.Slot(reader, 9))(reader, first, 0, &which, &flags, &time, &s), "read");
                    if (s != 0)
                        try
                        {
                            byte[] data = Array.Empty<byte>();
                            Com.Read(s, b => data = b.ToArray());
                            bool key = Com.Get(s, Com.CleanPoint, 0) != 0;
                            var f = new VideoFrame(data, key, (uint)(time / 10000));
                            if (key && !VideoGuard.Fine(f)) f = f with { Data = head.Concat(data).ToArray() };
                            if (!VideoGuard.Fine(f)) { frames.Clear(); return frames; }
                            frames.Add(f); size += f.Data.Length;
                        }
                        finally { Com.Free(ref s); }
                    if ((flags & 3) != 0) break;   // (its end, or an error)
                }
            }
            catch (Exception e) when (e is VideoException or IOException or UnauthorizedAccessException or OutOfMemoryException) { frames.Clear(); }
            finally { Com.Free(ref type); Com.Free(ref reader); }
            return frames;
        }
    }
}
