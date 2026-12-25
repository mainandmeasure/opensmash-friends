// SPDX-License-Identifier: GPL-3.0-or-later
// The clock behind everything that moves. Windows' own timer for windows gives 64 beats a second at best, often 32, and comes
// last after all else: what follows the mouse then lags. This one beats as often as the screen shows a picture (at most 120 times a
// second), and never has more than one beat waiting: a slow PC gets fewer pictures, not a queue of them.
#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OpenSmash.Launcher
{
    internal sealed class Beat : IDisposable
    {
        readonly Control _on;
        readonly Action _beat;
        readonly ManualResetEventSlim _go = new(false), _done = new(true);
        volatile bool _runs, _over;
        volatile int _every = 16;
        Thread? _thread;

        public Beat(Control on, Action beat) { _on = on; _beat = beat; }

        public bool Runs => _runs;
        /// <summary>how often at most, in milliseconds; 0: as often as the screen</summary>
        public void Start(int every = 0)
        {
            if (_over || !_on.IsHandleCreated) return;
            _every = every > 0 ? every : ScreenEvery();
            if (_runs) return;
            _runs = true;
            if (_thread == null) { _thread = new Thread(Loop) { IsBackground = true, Name = "Friends beat", Priority = ThreadPriority.AboveNormal }; _thread.Start(); }
            _go.Set();
        }
        public void Stop() { _runs = false; _go.Reset(); }
        public void Dispose() { _over = true; _runs = false; _go.Set(); _done.Set(); }

        void Loop()
        {
            nint timer = CreateWaitableTimerEx(0, null, 2, 0x1F0003);   // (CREATE_WAITABLE_TIMER_HIGH_RESOLUTION; 0 on an old Windows)
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double next = 0;
            try
            {
                while (!_over)
                {
                    _go.Wait();
                    if (_over) return;
                    double now = clock.Elapsed.TotalMilliseconds;
                    next = Math.Max(next + _every, now + 1);   // (late: no beats are made up for; and the window always gets a moment for the mouse)
                    long wait = -(long)((next - now) * 10000);
                    if (timer != 0 && SetWaitableTimer(timer, ref wait, 0, 0, 0, false)) WaitForSingleObject(timer, 200); else Thread.Sleep(Math.Max(1, (int)(next - now)));
                    if (_over || !_runs) continue;
                    _done.Reset();
                    try { _on.BeginInvoke(() => { try { if (_runs && !_over) _beat(); } finally { _done.Set(); } }); }
                    catch (InvalidOperationException) { _done.Set(); Stop(); continue; }   // (the window went, or gets a new handle: the next picture starts it again)
                    _done.Wait(1000);
                }
            }
            finally { if (timer != 0) CloseHandle(timer); }
        }

        static int _screen; static long _asked = -1;
        static int ScreenEvery()
        {
            if (_asked >= 0 && Environment.TickCount64 - _asked < 5000) return _screen;
            _asked = Environment.TickCount64;
            nint dc = GetDC(0); int hz = dc != 0 ? GetDeviceCaps(dc, 116) : 60; if (dc != 0) ReleaseDC(0, dc);
            return _screen = (int)Math.Round(1000.0 / Math.Clamp(hz <= 1 ? 60 : hz, 60, 120));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW")] static extern nint CreateWaitableTimerEx(nint security, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(nint timer, ref long due, int period, nint done, nint arg, bool resume);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint what, uint ms);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint what);
        [DllImport("user32.dll")] static extern nint GetDC(nint window);
        [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(nint dc, int what);
    }
}
