// SPDX-License-Identifier: GPL-3.0-or-later
using OpenSmash.Launcher;

static class MenuInputTests
{
    public static int Run()
    {
        int n = 0, bad = 0;
        void Check(bool ok, string what) { n++; if (!ok) { bad++; Console.WriteLine("FAIL " + what); } }
        Check(MenuInput.At(1) == new System.Drawing.PointF(-960, 540), "upper left");
        Check(MenuInput.At(961 + (540 << 16)).IsEmpty, "middle");
        Check(MenuInput.At(-1).X < -960 && MenuInput.At(0).X < -960, "bars and no pointer");
        int travel = 0;
        Check(MenuInput.Steps(ref travel, 90) == 0 && MenuInput.Steps(ref travel, 30) == 1, "small wheel movements");
        Check(MenuInput.Steps(ref travel, int.MinValue) == -4 && MenuInput.Steps(ref travel, int.MaxValue) == 4, "bounded wheel");
        Check(MenuInput.Volume(-1) == 0 && MenuInput.Volume(140) == 150 && MenuInput.Volume(300) == 300, "volume limits");
        int[] rows = [-1, -1, 1, 1, 1, -1];
        int Scroll(int at, int steps) => MenuInput.Scroll(at, steps, rows.Length, i => rows[i]);
        Check(Scroll(2, -1) == 5 && Scroll(5, 1) == 2, "side by side buttons scroll together");
        Check(Scroll(1, 4) == 0 && Scroll(5, -4) == 5, "wheel stops at each end");
        Check(Scroll(2, 1) == 1, "messages above the reply buttons");
        string absent = "";
        Check(!MenuInput.Missing("", [], ref absent), "Automatic stays");
        Check(!MenuInput.Missing("Headset", [], ref absent) && !MenuInput.Missing("Headset", ["Headset"], ref absent), "temporary gap");
        Check(!MenuInput.Missing("Headset", [], ref absent) && MenuInput.Missing("Headset", [], ref absent), "unplugged");
        Check(!MenuInput.Missing("Headset", [], ref absent) && !MenuInput.Missing("Desk", [], ref absent), "changed selection");
        Console.WriteLine($"Menu input {n} checks, {bad} failed");
        return bad == 0 ? 0 : 1;
    }
}
