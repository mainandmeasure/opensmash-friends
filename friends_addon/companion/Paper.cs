// SPDX-License-Identifier: GPL-3.0-or-later
// Draws text with emojis in color (Direct2D and DirectWrite, both part of Windows): WinForms' own drawing shows them in black
// and white only. The numbers are the methods' places in Windows' interfaces (d2d1.h, dwrite.h), which never change.
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    sealed unsafe class Paper : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct TargetSettings { public int Type, Format, Alpha; public float DpiX, DpiY; public int Usage, Level; }
        [StructLayout(LayoutKind.Sequential)] struct ColorF { public float R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)] struct RectF { public float L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct Rounded { public RectF Rect; public float X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct PointF2 { public float X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct RectI { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct Metrics { public float Left, Top, Width, WidthAll, Height, LayoutWidth, LayoutHeight; public uint Bidi, Lines; }
        [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int type, in Guid iid, void* options, out nint factory);
        [DllImport("dwrite.dll")] static extern int DWriteCreateFactory(int type, in Guid iid, out nint factory);

        nint _factory, _write, _target, _brush;
        readonly Dictionary<(float Px, bool Bold), nint> _formats = new();

        static nint Slot(nint o, int n) => (*(nint**)o)[n];
        static void Ok(int hr) => Marshal.ThrowExceptionForHR(hr);
        static void Free(ref nint o) { if (o != 0) Marshal.Release(o); o = 0; }

        public Paper()
        {
            Ok(D2D1CreateFactory(0, new Guid("06152247-6f50-465a-9245-118bfd3b6007"), null, out _factory));
            Ok(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out _write));
        }

        /// <summary>all drawing goes between Begin and End, onto a device context</summary>
        public void Begin(nint dc, Size size)
        {
            if (_target == 0)
            {
                var s = new TargetSettings { Format = 87, Alpha = 1, DpiX = 96, DpiY = 96 };   // (32 bits with alpha, one unit is one pixel)
                nint t, b;
                Ok(((delegate* unmanaged[Stdcall]<nint, TargetSettings*, nint*, int>)Slot(_factory, 16))(_factory, &s, &t));
                _target = t;
                var c = new ColorF { A = 1 };
                Ok(((delegate* unmanaged[Stdcall]<nint, ColorF*, void*, nint*, int>)Slot(_target, 8))(_target, &c, null, &b));
                _brush = b;
                ((delegate* unmanaged[Stdcall]<nint, int, void>)Slot(_target, 34))(_target, 2);   // (gray edges: colored ones need an opaque ground)
            }
            var r = new RectI { R = size.Width, B = size.Height };
            Ok(((delegate* unmanaged[Stdcall]<nint, nint, RectI*, int>)Slot(_target, 57))(_target, dc, &r));
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_target, 48))(_target);
        }

        public void End()
        {
            if (((delegate* unmanaged[Stdcall]<nint, void*, void*, int>)Slot(_target, 49))(_target, null, null) < 0) { Free(ref _brush); Free(ref _target); }   // (the graphics driver began anew: so do we)
        }

        static ColorF Of(Color c) => new() { R = c.R / 255f, G = c.G / 255f, B = c.B / 255f, A = c.A / 255f };
        void Paint(Color c) { var f = Of(c); ((delegate* unmanaged[Stdcall]<nint, ColorF*, void>)Slot(_brush, 8))(_brush, &f); }

        public void Clear(Color c) { var f = Of(c); ((delegate* unmanaged[Stdcall]<nint, ColorF*, void>)Slot(_target, 47))(_target, &f); }

        public void Fill(RectangleF r, Color c, float round = 0)
        {
            Paint(c);
            var o = new Rounded { Rect = new RectF { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom }, X = round, Y = round };
            ((delegate* unmanaged[Stdcall]<nint, Rounded*, nint, void>)Slot(_target, 19))(_target, &o, _brush);
        }

        /// <summary>from a to b, downwards or to the right</summary>
        public void Blend(RectangleF r, Color a, Color b, float round = 0, bool across = false)
        {
            var stops = stackalloc Stop[2]; stops[0] = new Stop { At = 0, C = Of(a) }; stops[1] = new Stop { At = 1, C = Of(b) };
            nint all = 0, brush = 0;
            try
            {
                Ok(((delegate* unmanaged[Stdcall]<nint, Stop*, uint, int, int, nint*, int>)Slot(_target, 9))(_target, stops, 2, 0, 0, &all));
                var line = new RectF { L = r.Left, T = r.Top, R = across ? r.Right : r.Left, B = across ? r.Top : r.Bottom };   // (its two points)
                Ok(((delegate* unmanaged[Stdcall]<nint, RectF*, void*, nint, nint*, int>)Slot(_target, 10))(_target, &line, null, all, &brush));
                var o = new Rounded { Rect = new RectF { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom }, X = round, Y = round };
                ((delegate* unmanaged[Stdcall]<nint, Rounded*, nint, void>)Slot(_target, 19))(_target, &o, brush);
            }
            finally { Free(ref brush); Free(ref all); }
        }
        [StructLayout(LayoutKind.Sequential)] struct Stop { public float At; public ColorF C; }

        /// <summary>what is drawn until Whole() is smaller or larger around a point</summary>
        public void Grow(float by, float x, float y) => Turn(new Matrix { A = by, D = by, X = x - x * by, Y = y - y * by });
        public void Whole() => Turn(new Matrix { A = 1, D = 1 });
        void Turn(Matrix m) => ((delegate* unmanaged[Stdcall]<nint, Matrix*, void>)Slot(_target, 30))(_target, &m);
        [StructLayout(LayoutKind.Sequential)] struct Matrix { public float A, B, C, D, X, Y; }

        public void Clip(RectangleF r) { var f = new RectF { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom }; ((delegate* unmanaged[Stdcall]<nint, RectF*, int, void>)Slot(_target, 45))(_target, &f, 1); }
        public void Unclip() => ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_target, 46))(_target);

        nint Format(float px, bool bold)
        {
            if (_formats.TryGetValue((px, bold), out nint f)) return f;
            fixed (char* family = "Segoe UI", locale = "en-us")
                Ok(((delegate* unmanaged[Stdcall]<nint, char*, nint, int, int, int, float, char*, nint*, int>)Slot(_write, 15))(_write, family, 0, bold ? 600 : 400, 0, 5, px, locale, &f));
            return _formats[(px, bold)] = f;
        }

        /// <summary>align: 0 left, 1 right, 2 center. Without wrap it is one line, cut off at the end of r. Its size comes back.</summary>
        public SizeF Text(string text, float px, bool bold, Color c, RectangleF r, int align = 0, bool wrap = false, bool draw = true)
        {
            nint layout, format = Format(px, bold);
            fixed (char* t = text)
                Ok(((delegate* unmanaged[Stdcall]<nint, char*, uint, nint, float, float, nint*, int>)Slot(_write, 18))(_write, t, (uint)text.Length, format, Math.Max(1, r.Width), Math.Max(1, r.Height), &layout));
            try
            {
                ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(layout, 3))(layout, align);
                ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(layout, 5))(layout, wrap ? 0 : 1);
                Metrics m;
                Ok(((delegate* unmanaged[Stdcall]<nint, Metrics*, int>)Slot(layout, 60))(layout, &m));
                if (draw)
                {
                    Paint(c);
                    var at = new PointF2 { X = r.X, Y = r.Y };
                    ((delegate* unmanaged[Stdcall]<nint, PointF2, nint, nint, int, void>)Slot(_target, 28))(_target, at, layout, _brush, 4 | (wrap ? 0 : 2));   // (color fonts; cut off)
                }
                return new SizeF(m.WidthAll, m.Height);
            }
            finally { Marshal.Release(layout); }
        }

        public void Dispose()
        {
            foreach (var f in _formats.Values) Marshal.Release(f);
            _formats.Clear();
            Free(ref _brush); Free(ref _target); Free(ref _write); Free(ref _factory);
        }
    }
}
