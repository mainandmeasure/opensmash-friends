// SPDX-License-Identifier: GPL-3.0-or-later
// Is somebody at this PC? As in Steam: away after 5 minutes without keyboard, mouse or controller, and at once when it is locked.
#nullable enable
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    static class AtPc
    {
        static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);
        static readonly string Test = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_AWAY") ?? "";   // (tests: a file that says so)
        static long _pad = Environment.TickCount64;

        /// <summary>asked every 10 s</summary>
        public static bool Away()
        {
            if (Test.Length > 0) return File.Exists(Test);
            if (PadUsed()) _pad = Environment.TickCount64;
            var last = new LastInput { Size = 8 };
            if (!GetLastInputInfo(ref last)) return false;
            uint idle = unchecked((uint)Environment.TickCount - last.Time);
            return Locked() || idle > Patience.TotalMilliseconds && Environment.TickCount64 - _pad > Patience.TotalMilliseconds;
        }

        // Windows does not count a controller as input. (A stick that drifts a little is nobody's hand.)
        static bool PadUsed()
        {
            try
            {
                for (uint i = 0; i < 4; i++)
                    if (XInputGetState(i, out var p) == 0 && (p.Buttons != 0 || p.Left > 60 || p.Right > 60 || Far(p.Lx) || Far(p.Ly) || Far(p.Rx) || Far(p.Ry))) return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            return false;
            static bool Far(short v) => v is > 14000 or < -14000;
        }

        // (the lock screen is a desktop of its own that no program of the user may open)
        static bool Locked()
        {
            nint desktop = OpenInputDesktop(0, false, 0x100);   // DESKTOP_SWITCHDESKTOP
            if (desktop == 0) return Marshal.GetLastWin32Error() == 5;
            CloseDesktop(desktop);
            return false;
        }

        [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
        [StructLayout(LayoutKind.Sequential)] struct Pad { public uint Packet; public ushort Buttons; public byte Left, Right; public short Lx, Ly, Rx, Ry; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint user, out Pad state);
        [DllImport("user32.dll", SetLastError = true)] static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);
    }
}
