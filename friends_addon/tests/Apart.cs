using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>What keeps the tests away from the player at this PC: no test invite on their clipboard, no stand-in game that their
/// own Friends app takes for a crash.</summary>
internal static class Apart
{
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(IntPtr of, int what, StringBuilder to, int size, IntPtr need);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);

    /// <summary>false: this runs in the user's own window station, so with their clipboard. Start it with apart.py</summary>
    public static bool Ready()
    {
        var name = new StringBuilder(256);
        if (GetUserObjectInformationW(GetProcessWindowStation(), 2, name, 512, IntPtr.Zero) && !name.ToString().Equals("WinSta0", StringComparison.OrdinalIgnoreCase)) return true;
        Console.WriteLine("FAIL this test uses the clipboard: start it with tests/apart.py");
        return false;
    }

    /// <summary>ends it like Kill, with an end that is not a crash's (Kill's is 0xFFFFFFFF)</summary>
    public static void Quit(this Process p) { if (!p.HasExited) TerminateProcess(p.Handle, 0); }
}
