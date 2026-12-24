// SPDX-License-Identifier: GPL-3.0-or-later
// The keyboard over the running game. While something of Friends is written or chosen there, and only then, the keys go to it and
// not to the game. The game's window keeps the focus all the time.
#nullable enable
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSmash.Launcher
{
    sealed class GameKeys : IDisposable
    {
        readonly HashSet<int> _held = new();     // keys kept from the game: their release is kept from it too
        readonly HashSet<int> _before = new();   // keys that were down when it began: the game has them, and gets their release
        readonly Control _home;
        readonly Action<int, int, bool, bool> _press;   // key, scan code, Ctrl, Alt
        readonly KeyHook _onKey;
        nint _game;       // whose keys they are
        int _session;     // a key that waits its turn belongs to one of these
        DateTime _off;
        nint _hook;

        public GameKeys(Control home, Action<int, int, bool, bool> press) { _home = home; _press = press; _onKey = OnKey; }

        public bool On { get; private set; }
        /// <summary>also while the key that ended it is still down</summary>
        public bool Busy => _hook != 0;

        /// <summary>the game's window when Smash is what the player looks at, else 0</summary>
        public static nint Smash()
        {
            nint w = GetForegroundWindow();
            if (w == 0) return 0;
            if (w == _last && Environment.TickCount64 - _lastAt < 2000) return _lastIs ? w : 0;
            GetWindowThreadProcessId(w, out int id);
            bool smash;
            try { using var p = System.Diagnostics.Process.GetProcessById(id); smash = p.ProcessName.Equals(FriendsCore.GameId.ProcessName, StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { smash = false; }
            (_last, _lastIs, _lastAt) = (w, smash, Environment.TickCount64);
            return smash ? w : 0;
        }
        static nint _last;
        static bool _lastIs;
        static long _lastAt;

        /// <summary>that window's process</summary>
        public static int Process(nint window) { GetWindowThreadProcessId(window, out int id); return id; }

        public bool Take(nint game)
        {
            Drop();
            _game = game;
            if (_game == 0) return false;
            for (int key = 8; key < 256; key++) if (GetAsyncKeyState(key) < 0) _before.Add(key);
            _session++;
            _hook = SetWindowsHookEx(13, _onKey, GetModuleHandle(null), 0);
            return On = _hook != 0;
        }

        /// <summary>the key that ended it, ENTER or ESC, is still down: the game gets neither its repetitions nor its release</summary>
        public void Let() { if (!On) return; On = false; _off = DateTime.UtcNow; if (_held.Count == 0) Drop(); }
        public void Drop() { if (_hook != 0) UnhookWindowsHookEx(_hook); _hook = 0; On = false; _held.Clear(); _before.Clear(); }

        /// <summary>false: the player went to another window, and the keys are that one's again</summary>
        public bool Look()
        {
            if (_hook != 0 && GetForegroundWindow() != _game) { Drop(); return false; }
            if (_hook != 0 && !On && (_held.Count == 0 || DateTime.UtcNow - _off > TimeSpan.FromSeconds(3))) Drop();
            return true;
        }

        public void Dispose() => Drop();

        nint OnKey(int code, nint what, nint data)
        {
            if (code < 0 || _hook == 0 || GetForegroundWindow() != _game) return CallNextHookEx(0, code, what, data);
            int key = Marshal.ReadInt32(data), scan = Marshal.ReadInt32(data, 4);
            bool down = what is 0x100 or 0x104;
            if (key is >= 0xA0 and <= 0xA5 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x14) return CallNextHookEx(0, code, what, data);   // (Shift, Ctrl, Alt, Windows, Caps Lock)
            if (_before.Contains(key)) { if (!down) _before.Remove(key); return CallNextHookEx(0, code, what, data); }
            if (!On) { bool kept = _held.Contains(key); if (!down) _held.Remove(key); return kept ? 1 : CallNextHookEx(0, code, what, data); }
            if (!down) return _held.Remove(key) ? 1 : CallNextHookEx(0, code, what, data);   // (pressed before this: the game hears its release)
            bool ctrl = GetAsyncKeyState(0x11) < 0, alt = GetAsyncKeyState(0x12) < 0;
            if (alt && !ctrl || ctrl && alt && key is 'J' or 'M' or 'V' || GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) return CallNextHookEx(0, code, what, data);   // (Alt+Tab, the hotkeys, Windows' own)
            _held.Add(key);
            int session = _session;
            _home.BeginInvoke(() => { if (session == _session && On) _press(key, scan, ctrl, alt); });
            return 1;
        }

        /// <summary>the sign a key means on the player's keyboard</summary>
        public static string Letter(int key, int scan, bool altGr)
        {
            var keys = new byte[256];
            if (GetAsyncKeyState(0x10) < 0) keys[0x10] = 0x80;
            if ((GetKeyState(0x14) & 1) != 0) keys[0x14] = 1;
            if (altGr) keys[0x11] = keys[0x12] = 0x80;
            var said = new StringBuilder(8);
            int n = ToUnicodeEx((uint)key, (uint)scan, keys, said, 8, 4, GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _)));
            return n > 0 ? said.ToString(0, Math.Min(n, said.Length)) : "";
        }

        /// <summary>whether a key went down since this was asked last (nothing is kept from the game)</summary>
        public static bool Pressed(int key) => (GetAsyncKeyState(key) & 0x8001) != 0;

        delegate nint KeyHook(int code, nint what, nint data);
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("user32.dll")] static extern nint SetWindowsHookEx(int kind, KeyHook hook, nint module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
        [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint what, nint data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern short GetKeyState(int key);
        [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder said, int size, uint flags, nint layout);
    }

    /// <summary>a see-through window over the game that never takes the focus or a click</summary>
    abstract class Overlay : Form
    {
        internal string Copy = "";   // (tests: a picture of it goes there)

        protected Overlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x80000 | 0x20; return p; } }   // NOACTIVATE, TOOLWINDOW, TOPMOST, LAYERED, TRANSPARENT

        protected void Draw(Size size, Action<nint, nint> paint)   // (the device context, and its pixels)
        {
            nint screen = GetDC(0), dc = CreateCompatibleDC(screen);
            var head = new BitmapHead { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
            nint dib = CreateDIBSection(dc, ref head, 0, out nint bits, 0, 0), was = SelectObject(dc, dib);
            try
            {
                paint(dc, bits);
                if (Copy.Length > 0) { using var picture = System.Drawing.Image.FromHbitmap(dib); picture.Save(Copy); }
                var at = Location; var from = Point.Empty; var blend = new Blend { Alpha = 255, Format = 1 };
                UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref from, 0, ref blend, 2);
            }
            finally { SelectObject(dc, was); DeleteObject(dib); DeleteDC(dc); ReleaseDC(0, screen); }
        }

        [StructLayout(LayoutKind.Sequential)] struct BitmapHead { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern nint GetDC(nint window);
        [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
        [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
        [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapHead head, uint use, out nint bits, nint section, uint offset);
        [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint what);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(nint what);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(nint window, nint screen, ref Point at, ref Size size, nint dc, ref Point from, int key, ref Blend blend, int flags);
    }
}
