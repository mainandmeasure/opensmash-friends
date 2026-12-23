// SPDX-License-Identifier: GPL-3.0-or-later
// Messages over the running game: a see-through window that never takes the focus or a click, so the game keeps its keyboard
// focus and its controller. While a message is typed, and only then, the keys go here and not to the game.
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class GameChat : Form
    {
        static readonly TimeSpan Life = TimeSpan.FromSeconds(9), Patience = TimeSpan.FromSeconds(30);
        readonly Paper _paper = new();
        readonly Typing _typing = new();
        readonly Func<List<string>> _friends;
        readonly Action<string, string> _say;
        readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
        readonly List<(string Who, string Text, DateTime Until)> _lines = new();
        readonly HashSet<int> _held = new();     // keys kept from the game: their release is kept from it too
        readonly HashSet<int> _before = new();   // keys that were down when typing began: the game has them, and gets their release
        nint _game;       // whose keys they are
        int _session;     // a key that waits its turn belongs to one of these
        bool _on;
        DateTime _off;
        readonly KeyHook _onKey;
        float _s = 1;
        string _to = "";
        nint _hook;
        internal string Copy = "";   // (tests: a picture of it goes there)
        DateTime _typed;
        public bool Typing => _on;
        /// <summary>they were removed or blocked: what is being written to them goes nowhere</summary>
        public void Forget(string friend) { if (_on && _to == friend) Stop(); }

        public GameChat(Func<List<string>> friends, Action<string, string> say)
        {
            _friends = friends; _say = say;
            _onKey = OnKey;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Text = "OpenSmash messages";
            _clock.Tick += (s, e) => Tick();
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x80000 | 0x20; return p; } }   // NOACTIVATE, TOOLWINDOW, TOPMOST, LAYERED, TRANSPARENT

        /// <summary>the game's window when Smash is what the player looks at, else 0</summary>
        public static nint Smash()
        {
            nint w = GetForegroundWindow();
            if (w == 0) return 0;
            GetWindowThreadProcessId(w, out int id);
            try { using var p = System.Diagnostics.Process.GetProcessById(id); return p.ProcessName.Equals("ssbu", StringComparison.OrdinalIgnoreCase) ? w : 0; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return 0; }
        }

        public void Line(string who, string text)
        {
            _lines.Add((who, text, DateTime.UtcNow + Life));
            if (_lines.Count > 6) _lines.RemoveAt(0);
            Up();
        }

        /// <summary>Ctrl+Alt+M: to whoever wrote last, or is played with. Pressed again it closes.</summary>
        public void Write(string to)
        {
            if (Typing) { Stop(); return; }
            var friends = _friends();
            if (friends.Count == 0) { Line("", "No friend is online."); return; }
            _to = friends.Contains(to) ? to : friends[0];
            _typing.Clear();
            Unhook();
            _game = Smash();
            if (_game == 0) return;
            for (int key = 8; key < 256; key++) if (GetAsyncKeyState(key) < 0) _before.Add(key);
            _typed = DateTime.UtcNow;
            _session++;
            _hook = SetWindowsHookEx(13, _onKey, GetModuleHandle(null), 0);
            _on = _hook != 0;
            Up();
        }

        // (the key that ended it, ENTER or ESC, is still down: the game gets neither its repetitions nor its release)
        void Stop() { _on = false; _off = DateTime.UtcNow; if (_held.Count == 0) Unhook(); _typing.Clear(); Up(); }
        void Unhook() { if (_hook != 0) UnhookWindowsHookEx(_hook); _hook = 0; _on = false; _held.Clear(); _before.Clear(); }

        void Tick()
        {
            if (_hook != 0 && GetForegroundWindow() != _game) { Unhook(); _typing.Clear(); Up(); return; }   // (never holds the keys of another program)
            if (Typing && DateTime.UtcNow - _typed > Patience) { Stop(); return; }
            if (_hook != 0 && !_on && (_held.Count == 0 || DateTime.UtcNow - _off > TimeSpan.FromSeconds(3))) Unhook();
            int before = _lines.Count;
            _lines.RemoveAll(l => l.Until < DateTime.UtcNow);
            if (_lines.Count != before || !Visible) Up();
        }

        void Up()
        {
            if (!Typing && _hook == 0 && _lines.Count == 0) { _clock.Stop(); Hide(); return; }
            nint game = Smash();
            if (game == 0) { Hide(); _clock.Start(); return; }
            var area = Screen.FromHandle(game).Bounds;
            _s = area.Height / 1080f;
            var size = new Size((int)(520 * _s), (int)(330 * _s));
            Bounds = new Rectangle(area.Left + (int)(28 * _s), area.Top + (int)(area.Height * .56f) - size.Height / 2, size.Width, size.Height);
            if (!Visible) Show();
            Draw(size);
            _clock.Start();
        }

        void Draw(Size size)
        {
            nint screen = GetDC(0), dc = CreateCompatibleDC(screen);
            var head = new BitmapHead { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
            nint dib = CreateDIBSection(dc, ref head, 0, out _, 0, 0), was = SelectObject(dc, dib);
            try
            {
                _paper.Begin(dc, size);
                Picture();
                _paper.End();
                if (Copy.Length > 0) { using var picture = Image.FromHbitmap(dib); picture.Save(Copy); }
                var at = Location; var from = Point.Empty; var blend = new Blend { Alpha = 255, Format = 1 };
                UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref from, 0, ref blend, 2);
            }
            finally { SelectObject(dc, was); DeleteObject(dib); DeleteDC(dc); ReleaseDC(0, screen); }
        }

        void Picture()
        {
            float s = _s, W = Width, y = Height, px = 17 * s;
            _paper.Clear(Color.FromArgb(0, 0, 0, 0));
            if (Typing)
            {
                y -= 48 * s;
                _paper.Fill(new RectangleF(0, y, W, 48 * s), Color.FromArgb(235, 12, 12, 14), 8 * s);
                _paper.Fill(new RectangleF(0, y, 4 * s, 48 * s), Theme.Accent);
                string to = "To " + _to + ": ";
                float w = _paper.Text(to, px, true, Theme.Accent, new RectangleF(14 * s, y + 12 * s, W / 2, 30 * s)).Width, room = W - w - 30 * s;
                string t = _typing.Text + "|";
                while (t.Length > 2 && _paper.Text(t, px, false, Theme.Text, new RectangleF(0, 0, 9000, 30 * s), draw: false).Width > room) t = t[(char.IsHighSurrogate(t[0]) ? 2 : 1)..];
                _paper.Text(t, px, false, Theme.Text, new RectangleF(14 * s + w, y + 12 * s, room, 30 * s));
                y -= 26 * s;
                string help = _typing.Offer.Count > 0 ? "← → choose    Tab take    1-9 with Ctrl" : ":word emojis    Enter send    Esc close" + (_friends().Count > 1 ? "    Tab next friend" : "");
                _paper.Text(help, 12 * s, false, Theme.Muted, new RectangleF(14 * s, y + 4 * s, W, 20 * s));
                if (_typing.Offer.Count > 0)
                {
                    float cell = W / Typing_Offers;
                    y -= 46 * s;
                    _paper.Fill(new RectangleF(0, y, W, 44 * s), Color.FromArgb(225, 12, 12, 14), 8 * s);
                    for (int i = 0; i < _typing.Offer.Count; i++)
                    {
                        if (i == _typing.Marked) _paper.Fill(new RectangleF(i * cell + 3 * s, y + 3 * s, cell - 6 * s, 38 * s), Color.FromArgb(90, 255, 255, 255), 6 * s);
                        _paper.Text(_typing.Offer[i], 24 * s, false, Theme.Text, new RectangleF(i * cell, y + 6 * s, cell, 40 * s), 2);
                    }
                }
                y -= 6 * s;
            }
            for (int i = _lines.Count - 1; i >= 0 && y > 40 * s; i--)
            {
                var l = _lines[i];
                string who = l.Who.Length > 0 ? l.Who + ": " : "", all = who + l.Text;
                var size = _paper.Text(all, px, false, Theme.Text, new RectangleF(0, 0, W - 28 * s, 1000), wrap: true, draw: false);
                float h = size.Height + 14 * s;
                y -= h;
                _paper.Fill(new RectangleF(0, y, Math.Min(W, size.Width + 28 * s), h), Color.FromArgb(205, 12, 12, 14), 8 * s);
                _paper.Text(all, px, false, Theme.Text, new RectangleF(14 * s, y + 7 * s, W - 28 * s, size.Height + 4), wrap: true);
                if (who.Length > 0) _paper.Text(who, px, false, Theme.Accent, new RectangleF(14 * s, y + 7 * s, W - 28 * s, px * 1.5f));
                y -= 5 * s;
            }
        }
        const int Typing_Offers = OpenSmash.Launcher.Typing.Offers;

        // ---- the keys, while a message is typed

        nint OnKey(int code, nint what, nint data)
        {
            if (code < 0 || _hook == 0 || GetForegroundWindow() != _game) return CallNextHookEx(0, code, what, data);
            int key = Marshal.ReadInt32(data), scan = Marshal.ReadInt32(data, 4);
            bool down = what is 0x100 or 0x104;
            if (key is >= 0xA0 and <= 0xA5 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x14) return CallNextHookEx(0, code, what, data);   // (Shift, Ctrl, Alt, Windows, Caps Lock)
            if (_before.Contains(key)) { if (!down) _before.Remove(key); return CallNextHookEx(0, code, what, data); }
            if (!_on) { bool kept = _held.Contains(key); if (!down) _held.Remove(key); return kept ? 1 : CallNextHookEx(0, code, what, data); }
            if (!down) return _held.Remove(key) ? 1 : CallNextHookEx(0, code, what, data);   // (pressed before this: the game hears its release)
            bool ctrl = GetAsyncKeyState(0x11) < 0, alt = GetAsyncKeyState(0x12) < 0;
            if (alt && !ctrl || ctrl && alt && (key == 'J' || key == 'M' || key == 'V') || GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) return CallNextHookEx(0, code, what, data);   // (Alt+Tab, the hotkeys, Windows' own)
            _held.Add(key);
            int session = _session;
            BeginInvoke(() => { if (session == _session) Press(key, scan, ctrl, alt); });
            return 1;
        }

        void Press(int key, int scan, bool ctrl, bool alt)
        {
            if (!Typing) return;
            _typed = DateTime.UtcNow;
            switch (key)
            {
                case 0x1B: Stop(); return;
                case 0x0D: string text = _typing.Text, to = _to; Stop(); if (text.Trim().Length > 0) _say(to, text); return;
                case 0x08: _typing.Back(ctrl); break;
                case 0x25: _typing.Move(-1); break;
                case 0x27: _typing.Move(1); break;
                case 0x09: if (!_typing.Take()) { var f = _friends(); if (f.Count > 0) _to = f[(f.IndexOf(_to) + 1) % f.Count]; } break;
                case 'V' when ctrl && !alt: try { if (Clipboard.ContainsText()) _typing.Add(Clipboard.GetText()); } catch (ExternalException) { } break;
                case >= '1' and <= '9' when ctrl && !alt: _typing.Take(key - '1'); break;
                default: if (!ctrl || alt) _typing.Add(Letter(key, scan, ctrl && alt)); break;
            }
            Up();
        }

        // (the sign a key means on the player's keyboard)
        static string Letter(int key, int scan, bool altGr)
        {
            var keys = new byte[256];
            if (GetAsyncKeyState(0x10) < 0) keys[0x10] = 0x80;
            if ((GetKeyState(0x14) & 1) != 0) keys[0x14] = 1;
            if (altGr) keys[0x11] = keys[0x12] = 0x80;
            var said = new StringBuilder(8);
            int n = ToUnicodeEx((uint)key, (uint)scan, keys, said, 8, 4, GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _)));
            return n > 0 ? said.ToString(0, Math.Min(n, said.Length)) : "";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Unhook(); _clock.Dispose(); _paper.Dispose(); }
            base.Dispose(disposing);
        }

        delegate nint KeyHook(int code, nint what, nint data);
        [StructLayout(LayoutKind.Sequential)] struct BitmapHead { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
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
