// Cards <built companion> <folder> speed: how smooth the launcher's page is. A real window on the hidden desktop with a real
// message loop; the mouse goes from tile to tile. Numbers are printed; only a page that is plainly too slow fails.
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

static class Speed
{
    const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr w, int m, IntPtr a, IntPtr b);

    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint n, nint h, uint ms, uint wake, uint flags);

    // (Windows slows a program whose windows nobody sees; the player sees theirs)
    [StructLayout(LayoutKind.Sequential)] struct Slow { public uint Version, Which, On; }
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(nint process, int what, ref Slow how, int size);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    public static int Run(Assembly app, string folder, Action<bool, string> check)
    {
        Directory.CreateDirectory(folder);
        // Suppress the startup intro explicitly during the UI frame-rate benchmark (startup intro is verified separately).
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_NO_INTRO", "1");
        var slow = new Slow { Version = 1, Which = 5 }; SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref slow, 12); timeBeginPeriod(1);
        var view = (FriendsView)typeof(Looks).GetMethod("View", All)!.Invoke(null, new object[] { 6 })!;
        view.GuideSeen = true;
        var link = new Told { View = view };
        var win = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.FriendsWindow", true)!, link, folder, SystemIcons.Application, (Action)(() => { }))!;
        var first = win.ClientSize;
        var page = win.GetType().GetProperty("Page")!.GetValue(win)!; var kind = page.GetType();
        T Of<T>(string name) => (T)kind.GetField(name, All)!.GetValue(page)!;
        win.StartPosition = FormStartPosition.Manual; win.Location = Point.Empty; win.Show(); win.Activate();
        // (the window's own message loop; the hand is another thread, as Windows' mouse is)
        void For(double seconds, Action<double>? hand = null)
        {
            bool over = false;
            var t = new Thread(() => { var c = Stopwatch.StartNew(); while (c.Elapsed.TotalSeconds < seconds) { hand?.Invoke(c.Elapsed.TotalSeconds); Thread.Sleep(5); } Volatile.Write(ref over, true); });
            t.Start();
            while (!Volatile.Read(ref over)) { Application.DoEvents(); MsgWaitForMultipleObjectsEx(0, 0, 50, 0x4FF, 4); }
            t.Join();
        }
        Console.WriteLine($"the window opens with {first.Width} x {first.Height}");
        foreach (var size in new[] { first, new Size(960, 540), new Size(1594, 897), new Size(1920, 1080), new Size(2560, 1440), new Size(2304, 1296), new Size(3072, 1728), new Size(3379, 1901), new Size(3840, 2160) })
        {
            win.ClientSize = size; For(1.5);
            var hits = ((System.Collections.IEnumerable)win.GetType().GetField("_hits", All)!.GetValue(win)!).Cast<object>().Select(o => ((string Id, RectangleF R))o).Where(h => h.Id.StartsWith("fr:tile")).Select(h => Point.Round(new PointF(h.R.X + h.R.Width / 2, h.R.Y + h.R.Height / 2))).ToList();
            int from = Of<int>("Painted"); double took = Of<double>("PaintTook"); var at = new List<double>(); var clock = Stopwatch.StartNew(); double due = 0; int n = 0; nint window = win.Handle;
            var watch = (Action)(() => at.Add(clock.Elapsed.TotalMilliseconds)); kind.GetField("Told", All)!.SetValue(null, watch);
            For(4, s =>
            {
                if (s < due || hits.Count == 0) return;
                due += .008; double way = s * 2.2 % (2 * (hits.Count - 1)); if (way > hits.Count - 1) way = 2 * (hits.Count - 1) - way;   // (a hand that goes along the row and back)
                int i = Math.Min((int)way, hits.Count - 2); double part = way - i; var p = hits.Count < 2 ? hits[0] : new Point((int)(hits[i].X + (hits[i + 1].X - hits[i].X) * part), hits[i].Y + n++ % 2);
                PostMessage(window, 0x200, 0, (nint)(p.Y << 16 | p.X));
            });
            clock.Stop();
            double elapsed = clock.Elapsed.TotalSeconds;
            kind.GetField("Told", All)!.SetValue(null, null);
            var gaps = at.Zip(at.Skip(1), (a, b) => b - a).OrderBy(g => g).ToList(); int frames = Of<int>("Painted") - from; double each = (Of<double>("PaintTook") - took) / Math.Max(1, frames);
            Console.WriteLine($"{size.Width,5} x {size.Height,-5} {hits.Count} tiles  {frames / elapsed,6:0.0} Home paints/s over {elapsed:0.000}s, drawing {each,6:0.0} ms, between two: middle {gaps.ElementAtOrDefault(gaps.Count / 2):0} ms, 95 of 100 {gaps.ElementAtOrDefault(gaps.Count * 95 / 100):0} ms, longest {gaps.LastOrDefault():0} ms");
            check(hits.Count > 1 && win.ClientSize == size && frames / elapsed >= 45, $"{size.Width} x {size.Height} moves smoothly");
        }
        win.Dispose();
        return 0;
    }
}
