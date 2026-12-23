// Stands in for the game in tests: writes what it was started with, a room code as a host, and ends when "stop" appears.
// Files in its folder change what it does: "fail" it closes at once; "restart" it starts itself again and ends, once, as the
// real one does from its settings menu; "window" it has a window, and closes with it; "quiet" its log names no rollback.
using System.Diagnostics;
using System.Runtime.InteropServices;
if (File.Exists("fail")) { Console.WriteLine("something is missing"); return 1; }
Console.WriteLine("ARGS " + string.Join(' ', args));
Console.WriteLine("CWD " + Environment.CurrentDirectory);
Console.WriteLine("PRIORITY " + Process.GetCurrentProcess().PriorityClass);
foreach (var k in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(k => k.StartsWith("SSBU_") || k.StartsWith("OPENSMASH_") || k.StartsWith("OSF_")).Order()) Console.WriteLine($"ENV {k}={Environment.GetEnvironmentVariable(k)}");
Console.WriteLine("[net] relay: Zed joined room " + Environment.GetEnvironmentVariable("SSBU_NET_ROOM") + " as 10.13.0.2");
if (!File.Exists("quiet")) Console.WriteLine("[rb] handshake: the other player is here\n[rb] online: agreed after 0.4 s (input delay 3)");
Console.Out.Flush();
if (Environment.GetEnvironmentVariable("SSBU_NET_HOST") == "1") { Thread.Sleep(700); File.WriteAllText("netplay_address.txt", "Internet: 127.0.0.9:39420\nroom code: 0FW00-28KKW\nRoom: " + Environment.GetEnvironmentVariable("SSBU_NET_ROOM") + "\n"); }
IntPtr window = File.Exists("window") ? CreateWindowExW(0, "STATIC", "game", 0x10CF0000, 0, 0, 200, 100, 0, 0, 0, 0) : 0;
for (int i = 0; i < 3000 && !File.Exists("stop"); i++)
{
    if (File.Exists("restart")) { File.Delete("restart"); Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false }); Thread.Sleep(300); return 0; }
    while (window != 0 && PeekMessageW(out var m, 0, 0, 0, 1)) DispatchMessageW(ref m);
    if (window != 0 && !IsWindow(window)) return 0;
    Thread.Sleep(100);
}
return 0;

[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string kind, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr more);
[DllImport("user32.dll")] static extern bool PeekMessageW(out Msg m, IntPtr window, uint from, uint to, uint remove);
[DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg m);
[DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
struct Msg { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; public uint Private; }
