// SPDX-License-Identifier: GPL-3.0-or-later
// Lets a window without a frame be snapped by Windows (dragged to an edge or corner, Win + arrow keys, the snap layouts) and
// maximized to the free part of its monitor. It looks as before: the frame Windows wants for that is never drawn.
#nullable enable
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OpenSmash.Launcher
{
    sealed class Snapping : NativeWindow
    {
        readonly Form _form;

        /// <summary>smallest: in pixels; a quarter of a small monitor has to be possible</summary>
        public static Snapping For(Form form, Size smallest) => new(form, smallest);

        Snapping(Form form, Size smallest)
        {
            _form = form;
            form.MinimumSize = smallest;
            form.HandleCreated += (_, _) => Attach();
            form.HandleDestroyed += (_, _) => ReleaseHandle();
            if (form.IsHandleCreated) Attach();
        }

        void Attach()
        {
            ReleaseHandle();
            AssignHandle(_form.Handle);
            int square = 1, none = unchecked((int)0xFFFFFFFE);   // (Windows 11 would round the corners and draw a line around it)
            DwmSetWindowAttribute(Handle, 33, ref square, 4);
            DwmSetWindowAttribute(Handle, 34, ref none, 4);
            SetWindowLong(Handle, -16, GetWindowLong(Handle, -16) | 0x00070000);   // WS_THICKFRAME, WS_MINIMIZEBOX, WS_MAXIMIZEBOX
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x37);   // (the same place and size, not in front, not active; the frame anew)
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x83 when m.WParam != IntPtr.Zero:   // WM_NCCALCSIZE: all of it is the page's
                    if (IsZoomed(Handle))
                    {
                        var r = Marshal.PtrToStructure<Box>(m.LParam);
                        var free = Screen.FromRectangle(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)).WorkingArea;
                        Marshal.StructureToPtr(new Box { Left = free.Left, Top = free.Top, Right = free.Right, Bottom = free.Bottom }, m.LParam, false);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                case 0x24:   // WM_GETMINMAXINFO: maximized is the monitor without its taskbar
                    base.WndProc(ref m);
                    var screen = Screen.FromHandle(Handle);
                    var info = Marshal.PtrToStructure<Limits>(m.LParam);
                    info.MaxAt = new Point(screen.WorkingArea.Left - screen.Bounds.Left, screen.WorkingArea.Top - screen.Bounds.Top);
                    info.MaxSize = new Point(screen.WorkingArea.Width, screen.WorkingArea.Height);
                    Marshal.StructureToPtr(info, m.LParam, false);
                    return;
                case 0x214 when Math.Abs(_form.Width * 9 - _form.Height * 16) > _form.Height:   // WM_SIZING: a snapped one is not forced back to 16:9
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Limits { public Point Reserved, MaxSize, MaxAt, MinTrack, MaxTrack; }
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
    }
}
