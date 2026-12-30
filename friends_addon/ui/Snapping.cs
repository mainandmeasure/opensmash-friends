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
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form,Snapping> Windows=new();
        Rectangle _maximize;
        int _caption;
        bool _maxPressed;
        bool _maxHovered;
        Action? _onMaxClicked;
        Func<Point, bool>? _isInteractiveAt;

        internal static void Frame(Form form, Rectangle maximize, int caption)
        {
            if (!Windows.TryGetValue(form, out var hook)) return;
            hook._maximize = maximize;
            hook._caption = caption;
        }

        internal static void Configure(Form form, Action? onMaxClicked, Func<Point, bool>? isInteractiveAt)
        {
            if (!Windows.TryGetValue(form, out var hook)) return;
            if (onMaxClicked != null) hook._onMaxClicked = onMaxClicked;
            if (isInteractiveAt != null) hook._isInteractiveAt = isInteractiveAt;
        }

        internal static bool IsMaxHovered(Form form) => Windows.TryGetValue(form, out var hook) && hook._maxHovered;

        /// <summary>smallest: in pixels; a quarter of a small monitor has to be possible</summary>
        public static Snapping For(Form form, Size smallest) => new(form, smallest);

        Snapping(Form form, Size smallest)
        {
            _form = form;
            Windows.Add(form,this);
            form.MinimumSize = smallest;
            form.ClientSizeChanged += (_, _) => { _caption = 0; _maximize = Rectangle.Empty; _maxHovered = false; };
            form.HandleCreated += (_, _) => Attach();
            form.HandleDestroyed += (_, _) => ReleaseHandle();
            if (form.IsHandleCreated) Attach();
        }

        void Attach()
        {
            ReleaseHandle();
            AssignHandle(_form.Handle);
            try
            {
                int square = 1, none = unchecked((int)0xFFFFFFFE);   // (Windows 11 would round the corners and draw a line around it)
                DwmSetWindowAttribute(Handle, 33, ref square, 4);
                DwmSetWindowAttribute(Handle, 34, ref none, 4);
            }
            catch { } // Safe fallback on Windows 10 / older display drivers
            // Include WS_CAPTION (0x00C00000) so dragging the window to top/left/right edges triggers native Windows Aero Snap!
            // WM_NCCALCSIZE returns 0 so zero Windows titlebar chrome is ever drawn.
            SetWindowLong(Handle, -16, GetWindowLong(Handle, -16) | 0x00C70000);   // WS_CAPTION, WS_THICKFRAME, WS_MINIMIZEBOX, WS_MAXIMIZEBOX
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x37);   // (the same place and size, not in front, not active; the frame anew)
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x84 when _caption > 0: // WM_NCHITTEST — persists cleanly while idle until layout/resize updates
                    base.WndProc(ref m);
                    if (m.Result != (IntPtr)1) return;
                    long pos = m.LParam.ToInt64();
                    Point hit = _form.PointToClient(new Point((short)pos, (short)(pos >> 16)));
                    if (_maximize.Contains(hit)) { m.Result = (IntPtr)9; return; } // HTMAXBUTTON enables Win11 Snap Layouts
                    bool overControl = _isInteractiveAt?.Invoke(hit) ?? false;
                    if (!overControl && hit.Y >= 6 && hit.Y < _caption && hit.X < _maximize.Left - _maximize.Width * 2)
                        m.Result = (IntPtr)2; // HTCAPTION enables native Windows Aero Snap drag!
                    return;
                case 0xA0: // WM_NCMOUSEMOVE — per-window hover state on HTMAXBUTTON
                    bool nowMax = m.WParam == (IntPtr)9;
                    if (nowMax != _maxHovered) { _maxHovered = nowMax; _form.Invalidate(); }
                    break;
                case 0xA1 when m.WParam == (IntPtr)9: // WM_NCLBUTTONDOWN on HTMAXBUTTON
                    _maxPressed = true;
                    m.Result = IntPtr.Zero;
                    return;
                case 0xA2 when m.WParam == (IntPtr)9: // WM_NCLBUTTONUP on HTMAXBUTTON — reliably triggers smooth toggle!
                    if (_maxPressed)
                    {
                        _maxPressed = false;
                        _maxHovered = false;
                        if (_onMaxClicked != null) _onMaxClicked();
                        else _form.WindowState = _form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    }
                    m.Result = IntPtr.Zero;
                    return;
                case 0x2A2: // WM_NCMOUSELEAVE
                    _maxPressed = false;
                    if (_maxHovered) { _maxHovered = false; _form.Invalidate(); }
                    break;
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
                case 0x214 when _caption>0 || Math.Abs(_form.Width * 9 - _form.Height * 16) > _form.Height:   // WM_SIZING: a snapped one is not forced back to 16:9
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
