// SPDX-License-Identifier: GPL-3.0-or-later
// "OpenSmash.Friends --steam-now": asks the Steam client on this PC what Steam's own friends window shows (who is online, away or
// in a game) through its published interface, writes that as lines of text, and ends. A process of its own, for a moment: Steam's
// library is not kept loaded in Friends, where it could stand in the way of an update of Steam, or take Friends down with it.
// Nothing is changed or sent, and no Steam account, name or password is used.
#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static class SteamNow
    {
        public const string Word = "--steam-now";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint LoadLibraryExW(string file, nint none, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern nint GetProcAddress(nint module, string name);

        delegate nint Make(string version, nint none);
        delegate int One(nint self);
        delegate int Two(nint self, int a);
        delegate void Leave(nint self, int pipe, int user);
        delegate nint Get(nint self, int user, int pipe, string version);
        delegate nint ByIndex(nint self, out ulong id, int i, int flags);
        delegate int StateOf(nint self, ulong id);
        [return: MarshalAs(UnmanagedType.I1)] delegate bool GameOf(nint self, ulong id, byte[] game);

        static T At<T>(nint o, int place) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), place * nint.Size));

        /// <summary>the part of the process that asks. A line for each friend who is not offline: account, state, the game's number, its kind (0 of Steam's shop)</summary>
        public static int Say()
        {
            string steam = SteamPlace.Folder(out uint me), dll = Path.Combine(steam, "steamclient64.dll");
            if (steam.Length == 0 || me == 0 || !File.Exists(dll)) return 1;
            nint lib = LoadLibraryExW(Path.GetFullPath(dll), 0, 8), make = lib == 0 ? 0 : GetProcAddress(lib, "CreateInterface");
            if (make == 0) return 2;
            nint client = Marshal.GetDelegateForFunctionPointer<Make>(make)("SteamClient020", 0);
            if (client == 0) return 3;
            int pipe = At<One>(client, 0)(client);
            if (pipe == 0) return 4;   // (Steam does not run)
            int user = At<Two>(client, 2)(client, pipe);
            var said = new StringBuilder("steam\n");
            try
            {
                nint friends = user == 0 ? 0 : At<Get>(client, 8)(client, user, pipe, "SteamFriends017");
                if (friends == 0) return 5;
                int n = Math.Min(At<Two>(friends, 3)(friends, 4), 5000);
                for (int i = 0; i < n; i++)
                {
                    At<ByIndex>(friends, 4)(friends, out ulong id, i, 4);
                    int state = At<StateOf>(friends, 6)(friends, id);
                    var game = new byte[64];
                    bool plays = At<GameOf>(friends, 8)(friends, id, game);
                    if (state is < 1 or > 6 && !plays) continue;
                    ulong which = plays ? BitConverter.ToUInt64(game) : 0;
                    said.Append(id).Append(' ').Append(state).Append(' ').Append(which & 0xFFFFFF).Append(' ').Append(which >> 24 & 0xFF).Append('\n');
                }
            }
            finally { if (user != 0) At<Leave>(client, 4)(client, pipe, user); At<Two>(client, 1)(client, pipe); }
            using var to = Console.OpenStandardOutput();
            to.Write(Encoding.ASCII.GetBytes(said.ToString()));
            return 0;
        }

        /// <summary>asks through such a process; null: Steam does not run, or did not answer</summary>
        public static async Task<string?> Ask()
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, Word) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            try
            {
                using var p = Process.Start(psi);
                if (p == null) return null;
                using var late = new CancellationTokenSource(8000);
                try
                {
                    string said = await p.StandardOutput.ReadToEndAsync(late.Token);
                    await p.WaitForExitAsync(late.Token);
                    return p.ExitCode == 0 && said.StartsWith("steam\n") ? said : null;
                }
                catch (OperationCanceledException) { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } return null; }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
        }
    }
}
