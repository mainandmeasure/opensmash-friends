// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShareActivated { [PreserveSig] int ActivateCompleted(nint operation); }

    [ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShareAgile { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ShareActivated : IShareActivated, IShareAgile
    {
        internal volatile bool Ready;
        public int ActivateCompleted(nint operation) { Ready = true; return 0; }
    }

    interface IShareCapture : IDisposable { bool Read(short[] stereo); }

    // The virtual device has no physical endpoint. Failure leaves the pictures alone.
    sealed unsafe class ShareSound : IShareCapture
    {
        [StructLayout(LayoutKind.Sequential)] struct Activation { public uint Type, Process, Exclude; }
        [StructLayout(LayoutKind.Explicit)] struct Variant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public uint Size;
            [FieldOffset(16)] public Activation* Data;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] internal struct Format
        {
            public ushort Tag, Channels;
            public uint Rate, Bytes;
            public ushort Block, Bits, Extra;
            public Format(ushort channels) => (Tag, Channels, Rate, Bytes, Block, Bits, Extra) =
                (1, channels, 48000, 96000u * channels, (ushort)(2 * channels), 16, 0);
        }
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
        [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int ActivateAudioInterfaceAsync(string device, in Guid iid, Variant* parameters,
            [MarshalAs(UnmanagedType.Interface)] IShareActivated callback, out nint operation);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
        nint _client, _capture;
        bool _com;
        readonly short[] _rest = new short[9600];
        int _from, _count, _filled;

        public ShareSound(nint window)
        {
            uint pid = (uint)Environment.ProcessId;
            if (window != 0 && (GetWindowThreadProcessId(window, out pid) == 0 || pid == 0)) throw new VideoException("window", -1);
            nint operation = 0, unknown = 0;
            try
            {
                Com.Ok(Com.CoInitializeEx(0, 0), "audio apartment"); _com = true;
                var request = new Activation { Type = 1, Process = pid, Exclude = window == 0 ? 1u : 0u };
                var blob = new Variant { Type = 65, Size = (uint)sizeof(Activation), Data = &request };
                Guid client = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                var done = new ShareActivated();
                Com.Ok(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", client, &blob, done, out operation), "process sound");
                for (int i = 0; !done.Ready && i < 200; i++) Thread.Sleep(5);
                if (!done.Ready) throw new VideoException("activation timeout", -1);
                int result; nint raw;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int*, nint*, int>)Com.Slot(operation, 3))(operation, &result, &raw), "activation");
                unknown = raw; Com.Ok(result, "audio client");
                _client = Com.As(unknown, client);
                if (_client == 0) throw new VideoException("audio client", -1);
                var format = new Format(2);
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, Format*, nint, int>)Com.Slot(_client, 3))
                    (_client, 0, 0x80020000, 500000, 0, &format, 0), "loopback");
                Guid capture = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                nint service;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Com.Slot(_client, 14))(_client, &capture, &service), "capture");
                _capture = service;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_client, 10))(_client), "start");
            }
            catch { Com.Free(ref unknown); Com.Free(ref operation); Dispose(); throw; }
            Com.Free(ref unknown); Com.Free(ref operation);
        }

        public bool Read(short[] stereo)
        {
            while (_filled < stereo.Length)
            {
                if (_count == 0)
                {
                    short* data; uint frames, flags;
                    int hr = ((delegate* unmanaged[Stdcall]<nint, short**, uint*, uint*, nint, nint, int>)Com.Slot(_capture, 3))
                        (_capture, &data, &frames, &flags, 0, 0);
                    Com.Ok(hr, "samples");
                    if (hr == 0x08890001 || frames == 0) return false;
                    try
                    {
                        if (frames > _rest.Length / 2) throw new VideoException("audio size", -1);
                        if ((flags & 1) != 0) _filled = 0;
                        _from = 0; _count = (int)frames * 2;
                        if ((flags & 2) != 0) Array.Clear(_rest, 0, _count);
                        else new ReadOnlySpan<short>(data, _count).CopyTo(_rest);
                    }
                    finally { Com.Ok(((delegate* unmanaged[Stdcall]<nint, uint, int>)Com.Slot(_capture, 4))(_capture, frames), "release"); }
                }
                int take = Math.Min(_count, stereo.Length - _filled);
                Array.Copy(_rest, _from, stereo, _filled, take);
                _filled += take; _from += take; _count -= take;
            }
            _filled = 0;
            return true;
        }

        public void Dispose()
        {
            if (_client != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_client, 11))(_client);
            Com.Free(ref _capture); Com.Free(ref _client);
            if (_com) { CoUninitialize(); _com = false; }
        }

        public static void Send(Func<IShareCapture> open, Func<bool> watching, Stopwatch clock, VideoKind kind, Action<byte[]> send)
        {
            new Thread(() =>
            {
                try
                {
                    if (!watching()) return;
                    using var capture = open();
                    var block = new short[VideoSound.Frames * 2];
                    int index = 0; long next = 0;
                    while (watching())
                    {
                        if (!capture.Read(block)) { Thread.Sleep(4); continue; }
                        long now = clock.ElapsedMilliseconds;
                        if (now - next > 55) next = Math.Max(0, now - 20);
                        if (next > now) continue;
                        if (watching()) send(VideoSound.Pack(kind, (uint)next, block, ref index));
                        next += 20;
                    }
                }
                catch (Exception e) when (e is VideoException or COMException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException or MarshalDirectiveException or InvalidCastException) { }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena TV sound" }.Start();
        }
    }
}
