// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Drawing;

namespace OpenSmash.Launcher;

internal static class MenuInput
{
    public static PointF At(int packed) => packed <= 0 ? new(-2000, -2000) :
        new(((packed - 1) & 65535) - 960, 540 - ((packed - 1) >> 16));

    public static int Steps(ref int travel, int delta)
    {
        travel += Math.Clamp(delta, -480, 480);
        int steps = travel / 120;
        travel %= 120;
        return steps;
    }

    public static int Scroll(int first, int steps, int count, Func<int, int> row)
    {
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            int at = Math.Clamp(first - Math.Sign(steps), 0, count - 1);
            if (steps < 0 && row(first) >= 0)
                while (at < count && row(at) == row(first)) at++;
            if (at >= count) break;
            while (at > 0 && row(at) >= 0 && row(at - 1) == row(at)) at--;
            first = at;
        }
        return first;
    }

    public static int Volume(float x) => Math.Clamp((int)MathF.Round(x / 280 * 30), 0, 30) * 10;

    public static bool Missing(string chosen, IEnumerable<string> available, ref string absent)
    {
        // Allow one incomplete scan while devices are changing.
        bool gone = chosen.Length > 0 && !available.Contains(chosen);
        bool fallback = gone && absent == chosen;
        absent = gone && !fallback ? chosen : "";
        return fallback;
    }
}
