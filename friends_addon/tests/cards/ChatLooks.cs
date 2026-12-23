// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.Globalization;
using OpenSmash.Launcher;

static class ChatLookTests
{
    public static void Run(Action<bool, string> check)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < .00001;

        var original = new ChatLook.Settings("stay", .015, .42, .27, .31, .7);
        string encoded = ChatLook.Format(original);
        check(encoded == "stay|0.015|0.42|0.27|0.31|0.7", "Look uses invariant decimal points");
        check(ChatLook.Parse(encoded) == original, "Look round trip");
        check(ChatLook.Parse(ChatLook.Format(ChatLook.Default)) == ChatLook.Default, "Default round trip");

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            check(ChatLook.Format(original) == encoded, "Formatting ignores the current culture");
            check(ChatLook.Parse(encoded) == original, "Parsing ignores the current culture");
        }
        finally { CultureInfo.CurrentCulture = culture; }

        string?[] broken =
        {
            null, "", " ", "stay", "fade|0.1|0.2", "old|0|0|0.3|0.3|1",
            "stay|0|0|0.3|0.3|1|extra", "fade|0|x|0.3|0.3|1",
            "stay|NaN|0|0.3|0.3|1", "fade|0|0|Infinity|0.3|1",
            "stay|0|0|0.3|0.3|-Infinity", "stay|0|0|0|0.3|1",
            "stay|0|0|0.3|-1|1", "stay|0,1|0|0.3|0.3|1",
            "fade|0|0|0.3|0.3|1e999"
        };
        foreach (string? value in broken)
            check(ChatLook.Parse(value) == ChatLook.Default, "Damaged look falls back: " + (value ?? "<null>"));

        var clamped = ChatLook.Parse("stay|-8|9|2|4|0.02");
        check(clamped.Mode == "stay" && clamped.X == 0 && Near(clamped.Y, .30) &&
            clamped.Width == .70 && clamped.Height == .70 && clamped.Opacity == .15,
            "Fractions and minimum opacity are clamped");
        check(ChatLook.Parse("fade|0|0|0.4|0.4|8").Opacity == 1, "Maximum opacity is clamped");
        check(Near(ChatLook.TextOpacity(.15f), .60) && Near(ChatLook.TextOpacity(1), 1),
            "Text opacity stays between 60 and 100 percent");

        var hd = new Rectangle(0, 0, 1920, 1080);
        var small = new Rectangle(-1280, 120, 1280, 720);
        var large = new Rectangle(1920, -400, 3840, 2160);
        var portrait = new Rectangle(-1080, -1920, 1080, 1920);
        var tiny = new ChatLook.Settings("fade", 1, 1, .00001, .00001, .8);
        var huge = new ChatLook.Settings("stay", 9, -9, 2, 2, .8);

        check(ChatLook.Bounds(ChatLook.Default, hd) == new Rectangle(28, 440, 520, 330),
            "Default panel preserves the original position and size");
        check(ChatLook.Bounds(tiny, hd) == new Rectangle(1640, 920, 280, 160),
            "Minimum size at 1080p");
        check(ChatLook.Bounds(tiny, large).Size == new Size(560, 320),
            "Minimum size doubles at 2160p");
        check(ChatLook.Bounds(huge, hd).Size == new Size(1344, 756),
            "Maximum size is 70 percent of the monitor");

        foreach (var area in new[] { hd, small, large, portrait })
        {
            foreach (var value in new[] { original, tiny, huge, ChatLook.Default })
            {
                var bounds = ChatLook.Bounds(value, area);
                check(area.Contains(bounds), "Panel stays on its monitor " + area);
                check(bounds.Width <= Math.Floor(area.Width * .7) &&
                    bounds.Height <= Math.Floor(area.Height * .7), "Maximum size on " + area);
                var saved = ChatLook.FromBounds(value, bounds, area);
                check(ChatLook.Bounds(ChatLook.Parse(ChatLook.Format(saved)), area) == bounds,
                    "Saving preserves pixel bounds on " + area);
            }
        }

        var start = new Rectangle(400, 300, 520, 330);
        var moved = ChatLook.Drag(start, hd, int.MinValue, int.MaxValue, 16);
        check(moved == new Rectangle(0, 750, 520, 330), "Dragging clamps both coordinates");
        var left = ChatLook.Drag(start, hd, 10000, 0, 1);
        check(left.Width == 280 && left.Right == start.Right, "Left resize anchors the right edge");
        var right = ChatLook.Drag(start, hd, -10000, 0, 2);
        check(right.Width == 280 && right.Left == start.Left, "Right resize anchors the left edge");
        var top = ChatLook.Drag(start, hd, 0, 10000, 4);
        check(top.Height == 160 && top.Bottom == start.Bottom, "Top resize anchors the bottom edge");
        var bottom = ChatLook.Drag(start, hd, 0, -10000, 8);
        check(bottom.Height == 160 && bottom.Top == start.Top, "Bottom resize anchors the top edge");

        foreach (int corner in new[] { 5, 6, 9, 10 })
        {
            var bounds = ChatLook.Drag(start, hd,
                (corner & 1) != 0 ? -10000 : 10000,
                (corner & 4) != 0 ? -10000 : 10000, corner);
            check(hd.Contains(bounds) && bounds.Width <= 1344 && bounds.Height <= 756,
                "Corner resize stays inside the monitor " + corner);
        }

        var rows = new[]
        {
            new ChatLook.Row("Alex", false, 22, 3000),
            new ChatLook.Row("Alex", false, 22, 2500),
            new ChatLook.Row("Bo", true, 22, 2000),
            new ChatLook.Row("Bo", true, 22, 1700),
            new ChatLook.Row("", false, 18, 1200),
            new ChatLook.Row("Bo", true, 22, 900)
        };
        var slots = new ChatLook.Slot[rows.Length];
        int first = ChatLook.Layout(rows, slots, 500, true);
        check(first == 0, "All rows fit in a tall panel");
        check(slots[0].Header && !slots[1].Header, "Alex has a single portrait and name");
        check(slots[2].Header && !slots[3].Header, "Own messages group together");
        check(!slots[4].Header && slots[5].Header, "A note has no portrait and interrupts a group");
        check(!ChatLook.Grouped(rows[0], rows[0] with { Mine = true }),
            "Matching names on opposite sides do not group");
        check(!ChatLook.Grouped(rows[4], rows[4]), "Program notes never group");
        check(Near(slots[1].Y - slots[0].Y - slots[0].Height, 3), "Grouped rows have a small gap");
        check(Near(slots[2].Y - slots[1].Y - slots[1].Height, 7), "Separate groups have a larger gap");
        check(Near(slots[^1].Y + slots[^1].Height, 500), "Newest settled message sits at the bottom");

        var group = new[]
        {
            new ChatLook.Row("Alex", false, 22, 1000),
            new ChatLook.Row("Alex", false, 22, 800),
            new ChatLook.Row("Alex", false, 22, 500)
        };
        var grouped = new ChatLook.Slot[group.Length];
        first = ChatLook.Layout(group, grouped, 91, true);
        check(first == 1 && grouped[1].Header && !grouped[2].Header,
            "Clipping history promotes the first visible message to group header");
        first = ChatLook.Layout(group, grouped, 53, true);
        check(first == 2 && grouped[2].Header, "A single visible message has a portrait");
        first = ChatLook.Layout(group, grouped, 0, true);
        check(first == group.Length, "Zero available height produces no rows");

        var longRow = new[] { new ChatLook.Row("Bo", true, 900, 1000) };
        var longSlot = new ChatLook.Slot[1];
        ChatLook.Layout(longRow, longSlot, 120, true);
        check(longSlot[0].Header && Near(longSlot[0].Y, 0) && Near(longSlot[0].Height, 120),
            "Oversized messages preserve their heading inside the available height");

        var arrival = new[]
        {
            new ChatLook.Row("Alex", false, 22, 2000),
            new ChatLook.Row("Bo", true, 22, 0)
        };
        var animation = new ChatLook.Slot[2];
        ChatLook.Layout(arrival, animation, 300, false);
        float before = animation[0].Y;
        arrival[1] = arrival[1] with { Age = 70 };
        ChatLook.Layout(arrival, animation, 300, false);
        float during = animation[0].Y;
        arrival[1] = arrival[1] with { Age = 140 };
        ChatLook.Layout(arrival, animation, 300, false);
        check(before > during && during > animation[0].Y, "Older messages make room smoothly");

        check(ChatLook.Opacity(0, true) == 0, "Entrance starts transparent");
        check(Near(ChatLook.Opacity(70, true), .5), "Entrance takes 140 ms");
        check(ChatLook.Opacity(140, true) == 1, "Entrance finishes fully visible");
        check(Near(ChatLook.Offset(0), 12), "Entrance begins 12 pixels away");
        check(ChatLook.Offset(105) < 0 && Near(ChatLook.Offset(140), 0), "Entrance overshoots and settles");
        check(ChatLook.Opacity(8999, true) == 1 && ChatLook.Opacity(9000, true) == 1,
            "Fade begins after nine seconds");
        check(Near(ChatLook.Opacity(9110, true), .5), "Halfway through the 220 ms fade");
        check(ChatLook.Opacity(9220, true) == 0, "Fade ends after 220 ms");
        check(!ChatLook.Expired(9219, false, false) && ChatLook.Expired(9220, false, false),
            "Fade expiry boundary");
        check(!ChatLook.Expired(100000, true, false) && ChatLook.Opacity(100000, false) == 1,
            "Stay keeps ordinary messages");
        check(ChatLook.Expired(9220, true, true), "Notes expire in stay mode");
        check(ChatLook.Writing == 6000 && ChatLook.Patience == 30000,
            "Writing indicators and composer patience have independent lifetimes");

        check(!ChatLook.NeedsFrame(Array.Empty<ChatLook.Row>(), true, false), "Empty stay panel is idle");
        check(!ChatLook.NeedsFrame(rows, true, false), "Settled stay panel is idle");
        check(!ChatLook.NeedsFrame(rows, false, false), "Waiting for the fade needs no animation frames");
        check(ChatLook.NeedsFrame(rows, true, true), "Writing dots request animation frames");
        check(ChatLook.NeedsFrame(0, true) && ChatLook.NeedsFrame(139, true) &&
            !ChatLook.NeedsFrame(140, true), "Entrance stops requesting frames");
        check(!ChatLook.NeedsFrame(8999, true) && ChatLook.NeedsFrame(9000, true) &&
            ChatLook.NeedsFrame(9219, true) && !ChatLook.NeedsFrame(9220, true),
            "Only the active fade requests frames");
        check(!ChatLook.NeedsFrame(9100, false), "Persistent messages do not animate at nine seconds");
        check(ChatLook.NeedsFrame(new[] { rows[4] with { Age = 9100 } }, true, false),
            "Fading notes request frames in stay mode");
        check(ChatLook.IdleDelay(long.MaxValue) >= 250 && ChatLook.IdleDelay(100) >= 250 &&
            ChatLook.IdleDelay(320) == 320, "Idle scheduling never asks for a fast timer");
        check(!Near(ChatLook.Dot(100, 0), ChatLook.Dot(100, 1)), "Writing dots move out of phase");
    }
}
