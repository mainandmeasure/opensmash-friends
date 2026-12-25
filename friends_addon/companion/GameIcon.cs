// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>The picture of a running Smash in the taskbar and in Alt + Tab: the one its Steam entry has, not the launcher's of before.
    /// Windows asks the window for it; nothing in the game or its files is changed.</summary>
    sealed class GameIcon : IDisposable
    {
        readonly string _file;
        Icon? _big, _small;
        readonly Dictionary<nint, int> _done = new();   // (twice each: a game may set its own while it starts)

        public GameIcon(string addon) => _file = Path.Combine(addon, "steam", "smash.ico");

        public void Look()
        {
            var there = new HashSet<nint>();
            foreach (var p in GameId.Running())
                using (p)
                    try { foreach (var w in GameId.Windows(p.Id)) { there.Add(w); if (_done.GetValueOrDefault(w) < 2 && Give(w)) _done[w] = _done.GetValueOrDefault(w) + 1; } }
                    catch (InvalidOperationException) { }
            foreach (var gone in _done.Keys.Where(w => !there.Contains(w)).ToList()) _done.Remove(gone);
        }

        internal bool Give(nint window)
        {
            try { _big ??= new Icon(_file, 256, 256); _small ??= new Icon(_file, 32, 32); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
            // (never waits for a game that hangs)
            return SendMessageTimeout(window, 0x80, 1, _big.Handle, 2, 200, out _) != 0 & SendMessageTimeout(window, 0x80, 0, _small.Handle, 2, 200, out _) != 0;
        }

        public void Dispose() { _big?.Dispose(); _small?.Dispose(); }

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] static extern nint SendMessageTimeout(nint window, uint what, nint which, nint icon, uint how, uint ms, out nint said);
    }
}
