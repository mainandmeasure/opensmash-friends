// SPDX-License-Identifier: GPL-3.0-or-later
// Native XInput controller navigation for OpenSmash Friends (60 Hz polling when foreground & not in a game):
//   - D-pad / Left Stick (deadzone + repeat delay): 2D spatial focus navigation
//   - LB / RB: switch Library / Catalog / Downloads tabs
//   - A: activate focused card, button, or toggle switch
//   - B: go back / close active modal
//   - X: open Options / contextual menu on focused game or friend
#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OpenSmash.Launcher
{
    internal sealed class PadNav : IDisposable
    {
        const ushort DPAD_UP = 0x0001, DPAD_DOWN = 0x0002, DPAD_LEFT = 0x0004, DPAD_RIGHT = 0x0008;
        const ushort BTN_LB = 0x0100, BTN_RB = 0x0200;
        const ushort BTN_A = 0x1000, BTN_B = 0x2000, BTN_X = 0x4000;
        const short Deadzone = 14000;
        const long InitialRepeatMs = 320, RepeatMs = 110;

        readonly Form _owner;
        readonly Func<bool> _paused;
        readonly Action<Keys> _onKey;
        readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
        ushort _prevButtons;
        Keys _heldDir = Keys.None;
        long _nextRepeatAt;
        bool _xinputMissing;

        [StructLayout(LayoutKind.Sequential)]
        struct XState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short Lx, Ly, Rx, Ry;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        static extern uint XInputGetState14(uint user, out XState state);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        static extern uint XInputGetState91(uint user, out XState state);

        bool _useFallback;

        public PadNav(Form owner, Func<bool> paused, Action<Keys> onKey)
        {
            _owner = owner;
            _paused = paused;
            _onKey = onKey;
            _timer.Tick += (_, _) => Poll();
            if (!Sheet.Still) _timer.Start();
        }

        bool ReadAny(out ushort buttons, out short lx, out short ly)
        {
            buttons = 0; lx = 0; ly = 0;
            if (_xinputMissing) return false;
            for (uint i = 0; i < 4; i++)
            {
                try
                {
                    uint rc = _useFallback ? XInputGetState91(i, out var s) : XInputGetState14(i, out s);
                    if (rc != 0) continue;
                    buttons |= s.Buttons;
                    if (Math.Abs((int)s.Lx) > Math.Abs((int)lx)) lx = s.Lx;
                    if (Math.Abs((int)s.Ly) > Math.Abs((int)ly)) ly = s.Ly;
                }
                catch (DllNotFoundException)
                {
                    if (!_useFallback) { _useFallback = true; i = uint.MaxValue; continue; }
                    _xinputMissing = true;
                    return false;
                }
                catch (EntryPointNotFoundException)
                {
                    _xinputMissing = true;
                    return false;
                }
            }
            return true;
        }

        void Poll()
        {
            if (_owner.IsDisposed || !_owner.Visible || _owner.WindowState == FormWindowState.Minimized || _paused())
            {
                _prevButtons = 0; _heldDir = Keys.None;
                return;
            }

            var active = Form.ActiveForm;
            bool isOwner = active == _owner;
            bool isOwnedModal = active != null && !isOwner && active.Owner == _owner;
            if (!isOwner && !isOwnedModal)
            {
                _prevButtons = 0; _heldDir = Keys.None;
                return;
            }

            if (!ReadAny(out ushort buttons, out short lx, out short ly)) return;

            ushort pressed = (ushort)(buttons & ~_prevButtons);
            _prevButtons = buttons;

            // Compute current 4-way direction from D-pad + Left Stick with deadzone
            Keys dir = Keys.None;
            if ((buttons & DPAD_UP) != 0 || ly > Deadzone) dir = Keys.Up;
            else if ((buttons & DPAD_DOWN) != 0 || ly < -Deadzone) dir = Keys.Down;
            else if ((buttons & DPAD_LEFT) != 0 || lx < -Deadzone) dir = Keys.Left;
            else if ((buttons & DPAD_RIGHT) != 0 || lx > Deadzone) dir = Keys.Right;

            long now = Environment.TickCount64;
            if (dir == Keys.None)
            {
                _heldDir = Keys.None;
            }
            else if (dir != _heldDir)
            {
                _heldDir = dir;
                _nextRepeatAt = now + InitialRepeatMs;
                Dispatch(dir, isOwnedModal ? active : null);
            }
            else if (now >= _nextRepeatAt)
            {
                _nextRepeatAt = now + RepeatMs;
                Dispatch(dir, isOwnedModal ? active : null);
            }

            if ((pressed & BTN_A) != 0) Dispatch(Keys.Enter, isOwnedModal ? active : null);
            if ((pressed & BTN_B) != 0) Dispatch(Keys.Escape, isOwnedModal ? active : null);
            if ((pressed & BTN_X) != 0) Dispatch(Keys.X, isOwnedModal ? active : null);
            if ((pressed & BTN_LB) != 0) Dispatch(Keys.PageUp, isOwnedModal ? active : null);
            if ((pressed & BTN_RB) != 0) Dispatch(Keys.PageDown, isOwnedModal ? active : null);
        }

        void Dispatch(Keys k, Form? modal)
        {
            if (modal != null)
            {
                if (k == Keys.Escape) { modal.Close(); return; }
                if (k is Keys.Down or Keys.Right) { modal.SelectNextControl(modal.ActiveControl, true, true, true, true); return; }
                if (k is Keys.Up or Keys.Left) { modal.SelectNextControl(modal.ActiveControl, false, true, true, true); return; }
                if (k == Keys.Enter)
                {
                    if (modal.ActiveControl is Button b) b.PerformClick();
                    else if (modal.ActiveControl is CheckBox cb) cb.Checked = !cb.Checked;
                    else if (modal.AcceptButton is IButtonControl ab) ab.PerformClick();
                }
                return;
            }
            _onKey(k);
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
        }
    }
}
