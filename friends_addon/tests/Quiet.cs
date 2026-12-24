// SPDX-License-Identifier: GPL-3.0-or-later
// A test that fails says so in its own output and ends. It never opens Windows' error box over what the player is doing.
#nullable enable
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class Quiet
{
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    [ModuleInitializer]
    internal static void Begin()
    {
        SetErrorMode(0x8003);   // no critical-error, crash or missing-file box; programs started from here inherit it
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine("FAIL unhandled: " + e.ExceptionObject);
            Console.Error.Flush();
            Environment.Exit(99);
        };
    }
}
