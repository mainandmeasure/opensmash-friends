// SPDX-License-Identifier: GPL-3.0-or-later
// The picture for the Arena TV: the game's window, or a whole screen, by Windows Graphics Capture; made small on the graphics card
// and read back a moment later, so nothing here ever waits for the game's own drawing.
#nullable enable
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    /// <summary>any picture on the graphics card, as a small one for the encoder (NV12, BT.709, black bars where the shape differs)</summary>
    sealed unsafe class VideoScaler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct Texture { public int Wide, High, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)] struct Content { public int Frame, InTop, InBottom, InWide, InHigh, OutTop, OutBottom, OutWide, OutHigh, Usage; }
        [StructLayout(LayoutKind.Sequential)] struct InView { public int FourCC, Dimension, Mip, Array; }
        [StructLayout(LayoutKind.Sequential)] struct OutView { public int Dimension, Mip, First, Size; }
        [StructLayout(LayoutKind.Sequential)] struct Stream { public int On, Out, In, Past, Future; public nint PastViews, View, FutureViews, PastRight, Right, FutureRight; }
        [StructLayout(LayoutKind.Sequential)] struct Data { public nint At; public int Row, Depth; }
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(nint adapter, int kind, nint module, uint flags, nint levels, int count, uint sdk, out nint device, out int level, out nint context);

        const int Behind = 3;
        readonly int _wide, _high;
        public nint Device;
        nint _context, _video, _drawing, _list, _maker, _small, _smallView;
        readonly nint[] _read = new nint[Behind];
        long _put, _taken;
        (int, int) _size;

        public VideoScaler(int wide, int high)
        {
            (_wide, _high) = (wide, high);
            try
            {
                Com.Ok(D3D11CreateDevice(0, 1, 0, 0x820, 0, 0, 7, out Device, out _, out _context), "graphics card");   // (0x20: BGRA, 0x800: video)
                nint dxgi = Com.As(Device, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"));
                if (dxgi != 0) { ((delegate* unmanaged[Stdcall]<nint, int, int>)Com.Slot(dxgi, 10))(dxgi, -7); Com.Free(ref dxgi); }   // (the game always comes first on the graphics card)
                _video = Com.As(Device, new Guid("10ec4d5b-975a-4689-b9e4-d0aac30fe333"));
                _drawing = Com.As(_context, new Guid("61f21c45-3c0e-4a74-9cea-67100d9ad5e4"));
                if (_video == 0 || _drawing == 0) throw new VideoException("no video on this graphics card", -1);
                _small = Make(new Texture { Wide = wide, High = high, Mips = 1, Array = 1, Format = 103, Samples = 1, Bind = 0x20 });   // (NV12, drawn into)
                for (int i = 0; i < Behind; i++) _read[i] = Make(new Texture { Wide = wide, High = high, Mips = 1, Array = 1, Format = 103, Samples = 1, Usage = 3, Cpu = 0x20000 });   // (read back)
            }
            catch { Dispose(); throw; }
        }

        public nint Make(Texture about, byte[]? bgra = null)
        {
            nint t;
            fixed (byte* p = bgra)
            {
                var first = new Data { At = (nint)p, Row = about.Wide * 4 };
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, Texture*, Data*, nint*, int>)Com.Slot(Device, 5))(Device, &about, bgra == null ? null : &first, &t), "texture");
            }
            return t;
        }

        void Fit(int wide, int high)
        {
            if (_size == (wide, high)) return;
            Com.Free(ref _smallView); Com.Free(ref _maker); Com.Free(ref _list);
            _size = default;
            var c = new Content { InTop = 60, InBottom = 1, InWide = wide, InHigh = high, OutTop = 30, OutBottom = 1, OutWide = _wide, OutHigh = _high, Usage = 1 };   // (1: speed)
            nint list, maker, view;
            Com.Ok(((delegate* unmanaged[Stdcall]<nint, Content*, nint*, int>)Com.Slot(_video, 10))(_video, &c, &list), "scaler"); _list = list;
            Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Com.Slot(_video, 4))(_video, _list, 0, &maker), "scaler"); _maker = maker;
            var o = new OutView { Dimension = 1 };
            Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint, OutView*, nint*, int>)Com.Slot(_video, 9))(_video, _small, _list, &o, &view), "scaler"); _smallView = view;
            uint full = 0, tv = 1 << 2 | 1 << 4;   // (in: all of 0 to 255; out: BT.709, 16 to 235)
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint*, void>)Com.Slot(_drawing, 28))(_drawing, _maker, 0, &full);
            ((delegate* unmanaged[Stdcall]<nint, nint, uint*, void>)Com.Slot(_drawing, 15))(_drawing, _maker, &tv);
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, void>)Com.Slot(_drawing, 37))(_drawing, _maker, 0, 0);   // (none of the driver's own improvements)
            float* black = stackalloc float[] { 16 / 255f, .5f, .5f, 1 };
            ((delegate* unmanaged[Stdcall]<nint, nint, int, float*, void>)Com.Slot(_drawing, 14))(_drawing, _maker, 1, black);
            _size = (wide, high);
        }

        /// <summary>the part of that texture, on its way to be small</summary>
        public void Put(nint texture, int wide, int high, Rect part)
        {
            if (_put - _taken >= Behind) return;   // (the card has more to do: this one is left out)
            Fit(wide, high);
            int w = Math.Max(2, part.Right - part.Left), h = Math.Max(2, part.Bottom - part.Top);
            double by = Math.Min((double)_wide / w, (double)_high / h);
            int tw = Math.Min(_wide, (int)(w * by + 1) & ~1), th = Math.Min(_high, (int)(h * by + 1) & ~1), x = (_wide - tw) / 2 & ~1, y = (_high - th) / 2 & ~1;
            var to = new Rect { Left = x, Top = y, Right = x + tw, Bottom = y + th };
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, Rect*, void>)Com.Slot(_drawing, 30))(_drawing, _maker, 0, 1, &part);
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, Rect*, void>)Com.Slot(_drawing, 31))(_drawing, _maker, 0, 1, &to);
            var v = new InView { Dimension = 1 };
            nint view;
            Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint, InView*, nint*, int>)Com.Slot(_video, 8))(_video, texture, _list, &v, &view), "picture");
            try
            {
                var s = new Stream { On = 1, View = view };
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, uint, Stream*, int>)Com.Slot(_drawing, 53))(_drawing, _maker, _smallView, 0, 1, &s), "scale");
            }
            finally { Com.Free(ref view); }
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Com.Slot(_context, 47))(_context, _read[_put % Behind], _small);
            ((delegate* unmanaged[Stdcall]<nint, void>)Com.Slot(_context, 111))(_context);
            _put++;
        }

        /// <summary>false: the card has not finished one yet. It never waits</summary>
        public bool Take(byte[] nv12)
        {
            if (_taken == _put) return false;
            nint from = _read[_taken % Behind];
            Data d;
            int code = ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, Data*, int>)Com.Slot(_context, 14))(_context, from, 0, 1, 0x100000, &d);
            if (code == unchecked((int)0x887A000A)) return false;   // (still drawing)
            Com.Ok(code, "read");
            try
            {
                for (int y = 0; y < _high * 3 / 2; y++) new ReadOnlySpan<byte>((byte*)d.At + (long)y * d.Row, _wide).CopyTo(nv12.AsSpan(y * _wide, _wide));
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Com.Slot(_context, 15))(_context, from, 0); }
            _taken++;
            return true;
        }

        public void Dispose()
        {
            Com.Free(ref _smallView); Com.Free(ref _maker); Com.Free(ref _list); Com.Free(ref _small);
            for (int i = 0; i < Behind; i++) Com.Free(ref _read[i]);
            Com.Free(ref _drawing); Com.Free(ref _video); Com.Free(ref _context); Com.Free(ref Device);
        }
    }

    interface IVideoGrab : IDisposable { /// <summary>the newest picture, small; false: nothing new</summary>
        bool Next(byte[] nv12); }

    sealed unsafe class VideoGrab : IVideoGrab
    {
        [StructLayout(LayoutKind.Sequential)] struct Size { public int Wide, High; }
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint name, in Guid id, out nint factory);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string text, int length, out nint made);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(nint text);
        [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int what, out VideoScaler.Rect value, int size);
        [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out VideoScaler.Rect r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(nint window, ref Size at);
        [DllImport("user32.dll")] static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] static extern bool IsIconic(nint window);
        [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, int how);
        const int Bgra = 87;

        readonly VideoScaler _scaler;
        readonly nint _window;
        nint _device, _item, _pool, _session;
        Size _size;

        /// <summary>window 0: the whole screen that the player looks at. Windows draws its coloured line around a shared screen, and that stays:
        /// it is the sign that it is on. Around the game there must be none: a Windows that insists on it shares no game</summary>
        public VideoGrab(nint window, int wide, int high)
        {
            _window = window;
            _scaler = new VideoScaler(wide, high);
            try
            {
                nint dxgi = Com.As(_scaler.Device, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c")), any = 0;
                try { Com.Ok(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out any), "device"); _device = Com.As(any, new Guid("a37624ab-8d5f-4650-9d3e-9eae3d9bc670")); }
                finally { Com.Free(ref any); Com.Free(ref dxgi); }
                nint from = Factory("Windows.Graphics.Capture.GraphicsCaptureItem", new Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"));
                try
                {
                    var id = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
                    nint item, of = window != 0 ? window : MonitorFromWindow(Foreground(), 1);
                    Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Com.Slot(from, window != 0 ? 3 : 4))(from, of, &id, &item), "nothing to capture");
                    _item = item;
                }
                finally { Com.Free(ref from); }
                Size size; Com.Ok(((delegate* unmanaged[Stdcall]<nint, Size*, int>)Com.Slot(_item, 7))(_item, &size), "size"); _size = size;
                if (size.Wide <= 0 || size.High <= 0) throw new VideoException("nothing to see there", -1);
                nint pools = Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", new Guid("589b103f-6bbc-5df5-a991-02e28b3b66d5")), pool, session;
                try { Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, int, int, Size, nint*, int>)Com.Slot(pools, 6))(pools, _device, Bgra, 2, _size, &pool), "frames"); _pool = pool; }
                finally { Com.Free(ref pools); }
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Com.Slot(_pool, 10))(_pool, _item, &session), "session"); _session = session;
                nint more = Com.As(_session, new Guid("67c0ea62-1f85-5061-925a-239be0ac09cb"));   // (newer Windows: no more than 30 pictures a second are even copied)
                if (more != 0) { ((delegate* unmanaged[Stdcall]<nint, long, int>)Com.Slot(more, 7))(more, 320_000); Com.Free(ref more); }
                if (window != 0)
                {
                    more = Com.As(_session, new Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e"));
                    if (more != 0) { ((delegate* unmanaged[Stdcall]<nint, byte, int>)Com.Slot(more, 7))(more, 0); Com.Free(ref more); }   // (no mouse pointer)
                    more = Com.As(_session, new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be"));
                    if (more == 0) throw new VideoException("this Windows draws a line around the game", -1);
                    int code = ((delegate* unmanaged[Stdcall]<nint, byte, int>)Com.Slot(more, 7))(more, 0);
                    Com.Free(ref more);
                    Com.Ok(code, "this Windows draws a line around the game");
                }
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_session, 6))(_session), "start");
            }
            catch { Dispose(); throw; }
        }

        [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] static extern nint Foreground();
        static nint Factory(string name, Guid id)
        {
            Com.Ok(WindowsCreateString(name, name.Length, out nint s), "name");
            try { Com.Ok(RoGetActivationFactory(s, id, out nint f), "Windows Graphics Capture"); return f; } finally { WindowsDeleteString(s); }
        }

        public bool Next(byte[] nv12)
        {
            if (_window != 0 && !IsWindow(_window)) throw new VideoException("the window is gone", -1);
            nint newest = 0;
            for (int i = 0; i < 3; i++)
            {
                nint f;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(_pool, 7))(_pool, &f), "next");
                if (f == 0) break;
                Done(ref newest);
                newest = f;
            }
            if (newest != 0)
                try { Small(newest); } finally { Done(ref newest); }
            return _scaler.Take(nv12);
        }

        void Small(nint frame)
        {
            Size now; Com.Ok(((delegate* unmanaged[Stdcall]<nint, Size*, int>)Com.Slot(frame, 8))(frame, &now), "size");
            nint surface, access = 0, texture = 0;
            Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(frame, 6))(frame, &surface), "surface");
            try
            {
                access = Com.As(surface, new Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"));
                var id = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                if (access == 0) return;
                nint t; Com.Ok(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Com.Slot(access, 3))(access, &id, &t), "texture"); texture = t;
                var part = new VideoScaler.Rect { Right = Math.Min(now.Wide, _size.Wide), Bottom = Math.Min(now.High, _size.High) };
                // (the game in a window: without its title bar)
                if (_window != 0 && !IsIconic(_window) && DwmGetWindowAttribute(_window, 9, out var all, 16) == 0 && GetClientRect(_window, out var inside))
                {
                    var at = new Size(); ClientToScreen(_window, ref at);
                    int l = at.Wide - all.Left, u = at.High - all.Top;
                    if (l >= 0 && u >= 0 && inside.Right > 16 && inside.Bottom > 16 && l + inside.Right <= part.Right && u + inside.Bottom <= part.Bottom)
                        part = new VideoScaler.Rect { Left = l, Top = u, Right = l + inside.Right, Bottom = u + inside.Bottom };
                }
                if (part.Right - part.Left >= 16 && part.Bottom - part.Top >= 16) _scaler.Put(texture, _size.Wide, _size.High, part);
            }
            finally { Com.Free(ref texture); Com.Free(ref access); Com.Free(ref surface); }
            if ((now.Wide, now.High) != (_size.Wide, _size.High) && now is { Wide: > 0, High: > 0 })
            {
                _size = now;
                Com.Ok(((delegate* unmanaged[Stdcall]<nint, nint, int, int, Size, int>)Com.Slot(_pool, 6))(_pool, _device, Bgra, 2, now), "frames");
            }
        }

        static void Done(ref nint thing)
        {
            if (thing == 0) return;
            nint c = Com.As(thing, new Guid("30d5a829-7fa4-4026-83bb-d75bae4ea99e"));   // (IClosable: at once, not when it is collected)
            if (c != 0) { ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(c, 6))(c); Com.Free(ref c); }
            Com.Free(ref thing);
        }

        public void Dispose() { Done(ref _session); Done(ref _pool); Com.Free(ref _item); Com.Free(ref _device); _scaler.Dispose(); }
    }
}
