// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    // The sink writer converts mono PCM to AAC. Fill holes on the picture timeline with silence.
    sealed unsafe class VideoAac
    {
        static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
            Aac = new("00001610-0000-0010-8000-00aa00389b71"), Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
            Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), Bits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"),
            Align = new("322de230-9eeb-43bd-ab7a-ff412251541d"), Bytes = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        readonly uint _stream, _start;
        readonly byte[][] _packets;
        int _at, _ms;

        static nint Type(bool compressed)
        {
            Com.Ok(Com.MFCreateMediaType(out var type), "audio type");
            try
            {
                Com.Set(type, Com.Major, Audio); Com.Set(type, Com.Sub, compressed ? Aac : Pcm);
                Com.Set(type, Channels, 1); Com.Set(type, Rate, 48000); Com.Set(type, Bits, 16);
                Com.Set(type, Bytes, compressed ? 8000u : 96000u);
                if (!compressed) Com.Set(type, Align, 2);
                return type;
            }
            catch { Com.Free(ref type); throw; }
        }

        public VideoAac(nint writer, uint start, byte[][] packets)
        {
            _start = start; _packets = packets;
            nint type = Type(true);
            try
            {
                uint stream;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Com.Slot(writer, 3))(writer, type, &stream), "AAC stream");
                _stream = stream;
                Com.Free(ref type); type = Type(false);
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Com.Slot(writer, 4))(writer, stream, type, 0), "PCM input");
            }
            finally { Com.Free(ref type); }
        }

        public void Until(nint writer, long end)
        {
            if (end < _start || end - _start > 60000) throw new VideoException("clip length", -1);
            while (_start + (long)_ms < end)
            {
                long stamp = _start + (long)_ms;
                while (_at < _packets.Length && VideoSound.Time(_packets[_at]) < stamp - 10) _at++;
                short[]? pcm = _at < _packets.Length && VideoSound.Time(_packets[_at]) < stamp + 10 ? VideoSound.Decode(_packets[_at++]) : null;
                nint sample = Com.Sample(MemoryMarshal.AsBytes((pcm ?? new short[VideoSound.Frames]).AsSpan()), _ms * 10000L, 200000);
                try { Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Com.Slot(writer, 6))(writer, _stream, sample), "AAC sample"); }
                finally { Com.Free(ref sample); }
                _ms += 20;
            }
        }

        public static byte[][] Load(string file)
        {
            const uint first = 0xFFFFFFFD;
            nint reader = 0, type = 0;
            try
            {
                if (!Com.Ready || new FileInfo(file) is not { Exists: true, Length: < 16 << 20 }) return [];
                Com.Ok(Com.MFCreateSourceReaderFromURL(file, 0, out reader), "audio reader");
                nint native;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Com.Slot(reader, 5))(reader, first, 0, &native), "audio");
                type = native;
                if (Com.GetId(type, Com.Sub) != Aac || Com.Get(type, Channels, 0) != 1 || Com.Get(type, Rate, 0) != 48000) return [];
                Com.Free(ref type); type = Type(false);
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Com.Slot(reader, 7))(reader, first, 0, type), "decode AAC");
                var packets = new List<byte[]>();
                short[] stereo = new short[VideoSound.Frames * 2];
                int fill = 0, index = 0;
                for (int i = 0; i < 3200 && packets.Count < 3000; i++)
                {
                    uint which, flags; long time; nint sample;
                    Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Com.Slot(reader, 9))
                        (reader, first, 0, &which, &flags, &time, &sample), "read AAC");
                    if (sample != 0)
                        try
                        {
                            Com.Read(sample, data =>
                            {
                                if (data.Length > 32768 || data.Length % 2 != 0) throw new VideoException("audio size", -1);
                                foreach (short value in MemoryMarshal.Cast<byte, short>(data))
                                {
                                    stereo[fill++] = value; stereo[fill++] = value;
                                    if (fill != stereo.Length) continue;
                                    packets.Add(VideoSound.Pack(VideoKind.Match, (uint)packets.Count * 20, stereo, ref index));
                                    fill = 0;
                                }
                            });
                        }
                        finally { Com.Free(ref sample); }
                    if ((flags & 3) != 0) break;
                }
                return packets.ToArray();
            }
            catch (Exception e) when (e is VideoException or IOException or UnauthorizedAccessException or OutOfMemoryException) { return []; }
            finally { Com.Free(ref type); Com.Free(ref reader); }
        }
    }
}
