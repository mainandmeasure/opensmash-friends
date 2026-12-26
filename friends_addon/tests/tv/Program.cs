// SPDX-License-Identifier: GPL-3.0-or-later
// The arena's big screen without a game: this program has the game's side of the shared memory, and reads what the companion writes there.
//   python tests\apart.py dotnet run --project tests\tv                       all but the browser
//   python tests\apart.py desktop dotnet run --project tests\tv -- web        a page of its own in the unseen browser: no net
//   python tests\apart.py dotnet run --project tests\tv -- pictures <folder>  what it looks like
#nullable enable
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Windows.Forms;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

static class Program
{
    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }
    const string A = "aaaaaaaaaaA", B = "bbbbbbbbbb-", C = "ccccccccc_1";

    sealed class Host : IGameMenuHost
    {
        public FriendsView View { get; } = new() { MyName = "P1" };
        public void Do(FriendsCommand c) { }
        public bool? Muted => null;
        public (string, string) Devices => ("", "");
        public void Choose(string m, string s) { }
        public string Root => "";
        public (string, string, ulong) CopiedCard() => ("", "", 0);
        public List<(string, string)> Lines(string f) => new();
        public (string, string, DateTime) Last(string f) => ("", "", default);
        public void Mic(bool on) { }
        public void Leaving(string what) { }
        public Task<bool> Invite(string f) => Task.FromResult(false);
    }

    sealed class FakePage : ITvPage
    {
        public TvPicture? Newest { get; set; }
        public string Trouble { get; set; } = "";
        public readonly List<string> Told = new();
        public bool Gone;
        public Action<string> Says = _ => { };
        public void Tell(string json) => Told.Add(json);
        public void Dispose() => Gone = true;
    }

    sealed class Colour : ITvSource
    {
        public string Name => "Test";
        public int Starts, Stops;
        public bool Playing { get; set; }
        public bool Plays => Playing;
        public TvPicture? Newest { get; set; }
        public void Start() => Starts++;
        public void Stop() => Stops++;
        public int Volume { get; set; }
        public static TvPicture Of(int w, int h, int serial, byte b, byte g, byte r) { var p = new byte[w * h * 4]; for (int i = 0; i < p.Length; i += 4) (p[i], p[i + 1], p[i + 2]) = (b, g, r); return new(p, w, h, serial); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["web"]) { Web(); return _bad; }
        if (args is ["pictures", var folder]) { Pictures(folder); return 0; }
        Links(); States(); Shows(); Scores(); Memory(); Whole();
        Console.WriteLine(_bad == 0 ? "all fine" : _bad + " FAILED");
        return _bad;
    }

    static void Links()
    {
        foreach (string s in new[] { "https://www.youtube.com/watch?v=" + A, "http://youtube.com/watch?list=x&v=" + A + "&t=10s", "youtu.be/" + A, "https://youtu.be/" + A + "?si=abc", "https://m.youtube.com/watch?v=" + A, "https://music.youtube.com/watch?v=" + A, "https://www.youtube.com/shorts/" + A, "https://www.youtube.com/live/" + A + "?x=1", "https://www.youtube.com/embed/" + A, "  https://youtu.be/" + A + "\r\n" })
            Check(TvLinks.Read(s) == A, "a link: " + s.Trim());
        foreach (string s in new[] { "", " ", A, "https://example.com/watch?v=" + A, "https://youtube.com.example.com/watch?v=" + A, "https://notyoutube.com/watch?v=" + A, "https://youtube.com@example.com/watch?v=" + A, "https://u:p@youtube.com/watch?v=" + A, "https://youtube.com:8080/watch?v=" + A, "javascript://youtube.com/watch?v=" + A, "file://youtube.com/" + A, "https://www.youtube.com/watch?v=short", "https://www.youtube.com/watch?v=" + A + "x", "https://www.youtube.com/redirect?q=http://example.com", "https://youtu.be/" + A + "/more", "https://youtu.be/" + A + " and more", "https://www.youtube.com/watch?v=aaaaaaaaa%22A", new string('a', 5000) })
            Check(TvLinks.Read(s) == "", "no link: " + (s.Length > 60 ? s[..60] : s));
    }

    static void States()
    {
        var s = new TvState(3, A, 1500, true, new[] { B, C });
        Check(TvState.Read(s.Text) is { } r && r.Text == s.Text && r.Next.Count == 2, "said and read back");
        Check(new TvState(int.MaxValue, A, TvState.Longest, true, Enumerable.Repeat(B, 10).ToArray()).Text.Length <= 220, "the longest fits");
        foreach (string t in new[] { "", "1", "2 1 " + A + " 0 1 -", "1 0 " + A + " 0 1 -", "1 -1 " + A + " 0 1 -", "1 1 " + A + " -5 1 -", "1 1 " + A + " 99999999 1 -", "1 1 " + A + " 0 2 -", "1 1 https://x 0 1 -", "1 1 " + A + "\" 0 1 -", "1 1 " + A + " 0 1 " + B + ",", "1 1 " + A + " 0 1 " + string.Join(",", Enumerable.Repeat(B, 11)), "1 1 - 0 1 -", "1 1 - 0 0 " + B, "1 99999999999 " + A + " 0 1 -", "1 1 " + A + " 0 1 - x", new string('1', 9000) })
            Check(TvState.Read(t) == null, "refused: " + (t.Length > 50 ? t[..50] : t));
    }

    static void Shows()
    {
        long now = 1000;
        TvShow one = null!, two = null!;
        bool line = true;
        int said = 0;
        one = new TvShow(t => { said++; if (line) two.Hear("one", t); }, () => now);
        two = new TvShow(t => { if (line) one.Hear("two", t); }, () => now);
        Check(one.Add(A) == 0 && two.Now.Id == A && two.Now.Playing, "a video starts at both");
        Check(two.Add(B) == 1 && one.Add(B) == -1 && one.Add(C) == 2 && one.Now.Next.SequenceEqual(two.Now.Next) && two.Now.Next.Count == 2, "both add to what comes next, nothing twice");
        now += 20000; one.Tick(); two.Tick();
        Check(one.At == 20000 && Math.Abs(two.At - one.At) < 50, "they are at the same place");
        two.PlayPause(); now += 5000;
        Check(!one.Now.Playing && one.At == 20000, "a pause is one for both"); one.PlayPause();
        now += 100000; two.Ended(A);
        if (two.Now.Id == A) { one.Ended(A); }
        Check(one.Now.Id == B && two.Now.Id == B && one.At == 0 && one.Now.Next.Count == 1, "over: the next one, at both, once");
        two.Skip(); Check(one.Now.Id == C, "next"); one.Skip(); Check(two.Now.Id == "" && one.Now.Id == "", "nothing more: it ends");
        for (int i = 0; i < 11; i++) one.Add("list" + i.ToString("0000000"));
        Check(one.Add(A) == -2, "ten at the most");

        now += 60000;
        var late = new TvShow(_ => { }, () => now);
        string text = ""; one = new TvShow(t => text = t, () => now); one.Add(A); now += 7000; one.Tick();
        Check(late.Hear("one", text) && late.Now.Id == A && Math.Abs(late.At - 7000) < 10, "who comes later is at the same place");
        int turn = late.Turn; now += 5000; one.Tick(); late.Hear("one", text); Check(late.Turn == turn, "said again: nothing jumps");
        late.Hear("one", (TvState.Read(text)! with { At = 60000 }).Text); Check(late.Turn == turn + 1 && late.At == 60000, "far out of step: it goes there");
        Check(!late.Hear("one", "1 1 http://example.com 0 1 -") && !late.Hear("one", "1 2000000000 " + B + " 0 1 -") && late.Now.Id == A, "bad words and a number that would lock all out change nothing");
        now += 20000; int ok = 0; for (int i = 0; i < 50; i++) if (late.Hear("one", new TvState(i + 5, B, 0, true, Array.Empty<string>()).Text)) ok++;
        Check(ok == 12, "a PC that goes wrong is not listened to without end");
        string took = ""; late = new TvShow(t => took = t, () => now); late.Hear("one", text); now += 17000; late.Tick(); Check(took.Contains(A), "whose show it was is gone: another goes on with it");
        // both change it in the same moment
        string s1 = "", s2 = ""; one = new TvShow(t => s1 = t, () => now); two = new TvShow(t => s2 = t, () => now); one.Add(A); two.Add(B); string f1 = s1, f2 = s2; one.Hear("two", f2); two.Hear("one", f1);
        Check(one.Now.What == two.Now.What, "two at once: the same one wins at both");
        one.Clear(); Check(one.Now.Id == "", "left: nothing of it stays");
    }

    static Near.Scene Fight(params int[] stocks)
    {
        var left = Enumerable.Repeat((byte)255, 8).ToArray(); int mask = 0;
        for (int i = 0; i < stocks.Length; i++) if (stocks[i] > -2) { mask |= 1 << i; left[i] = stocks[i] < 0 ? (byte)255 : (byte)stocks[i]; }
        return new Near.Scene(0, mask, mask, 0, new float[16], true, null, left);
    }
    static void Scores()
    {
        Check(TvScores.Winner(Fight(2, 0)) == 0 && TvScores.Winner(Fight(0, 0, 1)) == 2 && TvScores.Winner(Fight(1, 1)) == -1 && TvScores.Winner(Fight(1, -1)) == -1 && TvScores.Winner(Fight(0, 0)) == -1 && TvScores.Winner(Fight(3)) == -1 && TvScores.Winner(Near.Scene.None) == -1, "who won, and when it is not clear");
        var s = new TvScores(); var names = new Dictionary<int, string> { [0] = "P1", [1] = "P2" }; var none = new Dictionary<int, string>();
        void Match(uint arena, int a, int b) { s.Watch(arena, 1, Near.Scene.None, none); s.Watch(arena, 2, Fight(3, 3), names); s.Watch(arena, 2, Fight(a, b), names); s.Watch(arena, 3, Near.Scene.None, none); s.Watch(arena, 3, Near.Scene.None, none); s.Watch(arena, 0, Near.Scene.None, none); }
        Match(5, 1, 0); Match(5, 2, 0); Match(5, 0, 1); Match(5, 1, 1);
        Check(s.Wins["P1"] == 2 && s.Wins["P2"] == 1, "each match counts once, one that was not clear not at all");
        s.Start(); int serial = s.Newest!.Serial; Match(0, 0, 1); Check(s.Wins["P2"] == 2 && s.Newest!.Serial != serial, "the picture follows");
        s.Watch(5, 2, Fight(3, 1), names); s.Watch(5, 3, Fight(3, 1), none); s.Watch(5, 3, Fight(3, 0), none); s.Watch(5, 3, Fight(3, 0), none); s.Watch(5, 0, Near.Scene.None, none); Check(s.Wins["P1"] == 3, "the last stock is lost with the end of the fight");
        s.Watch(6, 0, Near.Scene.None, none); Check(s.Wins.Count == 0, "another arena begins anew");
    }

    static uint Pixel(MemoryMappedViewAccessor v, int place, int x, int y) { long at = TvLink.Frames + place * TvLink.Frame; return v.ReadUInt32(at + 16 + ((long)y * v.ReadInt32(at + 4) + x) * 4); }
    static MemoryMappedFile Game(out MemoryMappedViewAccessor v) { var f = MemoryMappedFile.CreateNew("Local\\osf_tv_" + Environment.ProcessId, TvLink.Size); v = f.CreateViewAccessor(); v.Write(0, 0x3154534F); v.Write(32, 33); return f; }

    static void Memory()
    {
        using var link = new TvLink();
        Check(!link.Attach(Environment.ProcessId), "a game without a TV");
        link.Film(Colour.Of(8, 8, 1, 1, 2, 3)); link.On(true); link.Show(new TvSprite[3]);
        using var f = Game(out var v);
        using var _ = v;
        link.Dispose(); Check(link.Attach(Environment.ProcessId), "a game with one");
        link.Film(Colour.Of(640, 360, 1, 10, 20, 30));
        int first = v.ReadInt32(20) - 1;
        Check(first is 0 or 1 && Pixel(v, first, 0, 0) == 0xff0a141e && Pixel(v, first, 639, 359) == 0xff0a141e && (v.ReadInt32(TvLink.Frames + first * TvLink.Frame) & 1) == 0, "a picture is there whole, its colours the game's way round");
        link.Film(Colour.Of(1280, 720, 2, 10, 20, 30)); int next = v.ReadInt32(20) - 1;
        Check(next == 1 - first && v.ReadInt32(TvLink.Frames + next * TvLink.Frame + 4) == 640 && Pixel(v, next, 320, 180) == 0xff0a141e, "the next one is beside it, and 1280 x 720 is made half");
        link.Film(Colour.Of(1024, 768, 3, 10, 20, 30)); int third = v.ReadInt32(20) - 1;
        Check(third == first && Pixel(v, third, 10, 180) == 0xff000000 && Pixel(v, third, 320, 180) == 0xff0a141e && Pixel(v, third, 629, 180) == 0xff000000, "another shape: black beside it");
        link.Film(Colour.Of(1919, 1079, 4, 255, 0, 255)); Check(Pixel(v, v.ReadInt32(20) - 1, 300, 100) == 0xffff00ff, "an odd size");
        int turn = v.ReadInt32(20); link.Film(new TvPicture(new byte[10], 640, 360, 5)); link.Film(new TvPicture(new byte[10], 0, -1, 5)); Check(v.ReadInt32(20) == turn, "one that lies about its size is left out");
        var clock = System.Diagnostics.Stopwatch.StartNew(); var big = Colour.Of(1920, 1080, 6, 1, 2, 3); clock.Restart(); for (int i = 0; i < 30; i++) link.Film(big);
        Console.WriteLine($"note a 1920 x 1080 picture is made small in {clock.ElapsedMilliseconds / 30.0:0.0} ms, on the TV's own thread");
        using (var b = Tv.Around()) { link.Picture(1, b); Check(v.ReadInt32(TvLink.StillsAt + 4) == b.Width && b.Width <= TvLink.StillWide && b.Height <= TvLink.StillHigh && b.GetPixel(b.Width * 7 / 10, b.Height / 2).A == 0 && b.GetPixel(b.Width / 2, b.Height / 3).A < 60, "the frame, with a hole for the picture, and a thin light on its glass"); }
    }

    static void Whole()
    {
        using var f = Game(out var v);
        using var _ = v;
        int me = Environment.ProcessId;
        string copied = "";
        var told = new List<string>();
        var pages = new List<FakePage>();
        using var tv = new Tv(true, told.Add, () => copied, () => (7u, Near.Scene.None, new Dictionary<int, string> { [0] = "P1" }), (html, every, heard) => { var p = new FakePage { Says = heard }; pages.Add(p); return p; });
        void Go(int ms, bool there = true, int phase = 0) { long end = Environment.TickCount64 + ms; do { tv.Step(me, there, phase); Thread.Sleep(15); } while (Environment.TickCount64 < end); }
        Go(60, false); Check(!tv.On && v.ReadInt32(4) == 0, "in no arena: off");
        Go(200); Check(tv.On && v.ReadInt32(4) == 1 && v.ReadInt32(16) == 5 && v.ReadInt32(20) != 0 && v.ReadInt32(TvLink.Frames + (v.ReadInt32(20) - 1) * TvLink.Frame + 4) == 160, "in an arena: it comes, with static");
        Go(500); Check(v.ReadInt32(TvLink.Frames + (v.ReadInt32(20) - 1) * TvLink.Frame + 4) == 640, "then its channel");
        int frame = v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame); Go(300); Check(v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame) == frame, "a still channel writes nothing more");
        Go(60, true, 1); Check(!tv.On && v.ReadInt32(4) == 0, "a match: off at once");
        frame = v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame); Go(300, true, 2); Check(v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame) == frame, "and nothing is written in it");
        Go(700); Check(tv.On, "after it: there again");

        // the remote, as it is pressed in the Arena Menu
        using var menu = new NativeMenu(new Host()) { Tv = tv };
        tv.Changed = menu.News;
        menu.Pressed(new[] { "open", "arena" });
        void Press(string key) { if (menu.Tiles.All(t => t.Key != key)) Check(false, "there is a tile " + key); menu.Pressed(new[] { "choose", key }); }
        Press("tv"); Check(menu.Title == "TV Remote" && menu.Tiles.Any(t => t.Key == "tvpaste") && menu.Tiles.All(t => t.Key != "tvplay"), "the TV Remote");
        Press("tvpaste"); Check(menu.Message == "Copy a YouTube link first." && tv.Channel == tv.Scores && pages.Count == 0, "nothing copied: it says so, and no browser opens");
        copied = "https://youtu.be/" + A; Press("tvpaste");
        Go(300); Check(tv.Tube && pages.Count == 1 && told.Count > 0 && TvState.Read(told[^1])?.Id == A && menu.Tiles.Any(t => t.Key == "tvplay" && t.Name == "Pause"), "a link: YouTube is on, the friends are told");
        pages[0].Says("{\"is\":\"ready\"}"); pages[0].Newest = Colour.Of(640, 360, 1, 0, 0, 200); Go(900);
        Check(pages[0].Told.Count == 1 && pages[0].Told[0].Contains(A) && pages[0].Told[0].Contains("\"volume\":20"), "the player is told what and how loud (40 of 100 is 20: never over a voice)");
        Check(Pixel(v, v.ReadInt32(20) - 1, 100, 100) == 0xff0000c8, "its pictures are on the TV");
        for (int i = 0; i < 9; i++) Press("tvmore"); Go(300); Check(tv.Volume == 100 && pages[0].Told[^1].Contains("\"volume\":50"), "the loudest is half");
        foreach (string bad in new[] { "", "[]", "7", "{\"is\":5}", "{", "{\"is\":\"ended\",\"id\":\"" + B + "\"}", new string('x', 5000) }) pages[0].Says(bad);
        Check(tv.Show.Now.Id == A, "what the page says is not trusted");
        copied = "https://youtu.be/" + B; Press("tvpaste"); Check(menu.Message.StartsWith("Up next") && menu.Tiles.Any(t => t.Name == "Next (1)"), "up next");
        tv.Heard("P2", new TvState(tv.Show.Now.Number + 1, C, 3000, true, Array.Empty<string>()).Text); Go(300); Check(pages[0].Told[^1].Contains(C), "a friend put on another one");
        Press("tvfull"); Go(30); float wide = v.ReadSingle(TvLink.Head + 3 * TvLink.One + 24); Check(wide == 1920 && v.ReadSingle(TvLink.Head + 3 * TvLink.One + 8) == 416, "full screen, from the wall");
        Press("tvcorner"); Check(v.ReadSingle(TvLink.Head + 3 * TvLink.One + 24) == 400, "the corner");
        int Music() => v.ReadInt32(44); int GameIs() => v.ReadInt32(48);
        Check(Music() == 100, "nothing is heard of it yet: the game's music stays");
        pages[0].Says("{\"is\":\"title\",\"id\":\"" + C + "\",\"title\":\"A song\"}"); Go(400); Check(Music() == 0 && GameIs() == 100 && v.ReadInt32(40) != 0, "it plays: the game's music gives way");
        Go(400, false, 1); Check(!pages[0].Gone && !tv.On && v.ReadInt32(4) == 0 && Music() == 0, "a match: its picture goes, its sound stays instead of the match's music");
        Go(200, false, 2); int films = v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame); Go(300, false, 2); Check(v.ReadInt32(TvLink.Frames) + v.ReadInt32(TvLink.Frames + TvLink.Frame) == films, "and no picture is written in it");
        Go(700); Check(tv.On && !pages[0].Gone && pages.Count == 1 && Music() == 0, "after it: seen again, and it never stopped");
        Press("gameless"); Go(30); Check(GameIs() == 90 && tv.Game == 90, "the game itself quieter"); Press("gamemore"); Press("gamemore"); Go(30); Check(GameIs() == 100, "and never over its own");
        Press("tvplay"); Go(400); Check(Music() == 100, "paused: the game's music is back"); Press("tvplay"); Go(300); Check(Music() == 0, "and on again");
        Press("tvmatch"); Check(!tv.Matches, "In a Match: the game's music");
        Go(400, false, 1); Check(pages[0].Gone && !tv.On && Music() == 100, "a match then: the browser is closed, the music is the game's");
        Go(700); Check(tv.On && tv.Place == TvPlace.Corner && pages.Count == 2, "after it: again, where it was");
        Press("tvoff"); Go(700); Check(!tv.On && pages[1].Gone && menu.Tiles.Any(t => t.Key == "tvon"), "off: nothing of it runs");
        tv.Heard("P2", new TvState(tv.Show.Now.Number + 1, A, 0, true, Array.Empty<string>()).Text); Go(300); Check(pages.Count == 2 && !tv.On, "off stays off, whatever a friend plays");
        Press("tvon"); var own = new Colour { Newest = Colour.Of(1280, 720, 1, 9, 9, 9) }; tv.Add(own); tv.Tune(own); Go(700); Check(own.Starts > 0 && Pixel(v, v.ReadInt32(20) - 1, 9, 9) == 0xff090909 && own.Volume == 50, "another builder's channel plugs in");
        tv.Tune(tv.Scores); ITvSource? fight = own; tv.Fight = () => fight; Go(400); Check(tv.Channel == own, "a friend fights: it comes on by itself where the scoreboard was");
        var shared = new Colour { Newest = Colour.Of(1280, 720, 1, 8, 8, 8) }; tv.Add(shared);
        fight = shared; Go(400); Check(tv.Channel == shared, "the match is over and a screen is shared: that one"); fight = own; Go(400); Check(tv.Channel == own, "and the next match goes first again"); tv.Remove(shared);
        fight = null; Go(400); Check(tv.Channel == tv.Scores, "it is over: the scoreboard again");
        fight = own; Go(400); tv.Tune(tv.Scores); Go(600); Check(tv.Channel == tv.Scores, "who put the scoreboard back keeps it for that match"); fight = null; Go(400); tv.Tune(own);
        tv.Remove(own); Check(own.Stops > 0 && tv.Channel == tv.Scores, "and out");
        tv.Heard("P2", "2 4"); tv.Heard("P2", "2 1"); foreach (string bad in new[] { "2 ", "2 -1", "2 9999", "2 x" }) tv.Heard("P3", bad); Check(tv.Scores.Wins["P2"] == 4 && !tv.Scores.Wins.ContainsKey("P3"), "a friend says how often they won: never fewer, and nothing odd");
        tv.Me = () => "P1"; tv.Scores.Told("P1", 2); told.Clear(); Go(700); Check(told.Count(t => t == "2 2") == 1, "one's own wins are told, once");
        tv.Step(0, false, 0); Check(!tv.On && tv.Show.Now.Id == "", "the game ended: all of it");
        var n = Tv.Noise(.5f); int top = 0; for (int i = 44; i < n.Length; i += 2) top = Math.Max(top, Math.Abs((int)BitConverter.ToInt16(n, i))); Check(n.Length == 44 + 22050 * 420 / 1000 * 2 && top is > 500 and < 9000, "the static's sound is a quiet one: " + top);

        // two channels at once: beside, stacked, pop-out, swap (primary audio only), disconnect fallback, match cleanup
        Go(400);
        var ch1 = new Colour { Newest = Colour.Of(640, 360, 1, 20, 40, 200) };
        var ch2 = new Colour { Newest = Colour.Of(640, 360, 1, 200, 40, 20) };
        tv.Add(ch1); tv.Add(ch2); tv.Tune(ch1); tv.Move(TvPlace.Full); Go(400);
        Check(tv.Place == TvPlace.Full && tv.Both == TvBoth.One && tv.Second == null, "full screen starts single-channel");
        tv.Around(1); Go(450);
        Check(tv.Both == TvBoth.Beside && tv.Second != null && tv.Channel.Volume > 0 && tv.Second.Volume == 0, "beside: two channels, primary audio only");
        Check(v.ReadInt32(16) == 8 && v.ReadInt32(56) != 0, "beside writes 8 sprites and populates second film");
        tv.Around(1); Go(100); Check(tv.Both == TvBoth.Stacked, "d-pad right cycles to stacked");
        tv.Around(1); Go(100); Check(tv.Both == TvBoth.PopOut, "d-pad right cycles to pop-out");
        var beforeMain = tv.Channel; var beforeSec = tv.Second!; int s1 = ch1.Starts, s2 = ch2.Starts;
        tv.Swap(); Go(100);
        Check(tv.Channel == beforeSec && tv.Second == beforeMain && tv.Channel.Volume > 0 && tv.Second.Volume == 0 && ch1.Starts == s1 && ch2.Starts == s2, "swap exchanges primary/secondary and audio without restarting");
        tv.PopOut(); Go(100);
        Check(tv.Both == TvBoth.One && tv.Second == null && v.ReadInt32(56) == 0, "pop-out toggle returns to one channel and clears second film");
        tv.PopOut(); Go(200);
        Check(tv.Both == TvBoth.PopOut && tv.Second != null, "pop-out toggle re-enables pop-out");
        // match cleanup resets two-channel state
        Go(150, true, 1);
        Check(!tv.On && tv.Second == null && tv.Both == TvBoth.One && v.ReadInt32(56) == 0, "match start cleans up second channel and layout");
        Go(500, true, 0);
        tv.Watch(); Go(200);
        Check(tv.Place == TvPlace.Full && tv.Both == TvBoth.PopOut && tv.Second != null, "Watch restores last two-channel layout");
        // L1: explicitly select ch2 as secondary and assert removal fallback
        for (int tries = 0; tries < 6 && tv.Second != ch2; tries++) tv.NextSecond();
        Check(tv.Second == ch2, "explicitly selected ch2 as secondary channel");
        tv.Remove(ch2);
        Check(tv.Second != ch2, "disconnected second source is replaced or cleared");
        // M1: live offer disappearing without Remove() collapses or replaces auto-selected secondary
        var live = new Colour { Newest = Colour.Of(640, 360, 1, 10, 200, 10) };
        tv.Add(live); tv.Tune(ch1); tv.Arranged(TvBoth.Beside);
        for (int tries = 0; tries < 6 && tv.Second != tv.Scores; tries++) tv.NextSecond();
        ITvSource? liveOffer = live; tv.Fight = () => liveOffer; Go(400);
        Check(tv.Second == live, "live fight auto-placed as secondary");
        liveOffer = null; Go(400);
        Check(tv.Second != live, "disconnected live offer cleared from secondary without Remove");
        // M1 (case B): pre-existing live offer before opening Beside still cleans up on disconnect
        tv.Arranged(TvBoth.One); tv.Tune(ch1);
        liveOffer = live; Go(350);
        tv.Arranged(TvBoth.Beside); Go(200);
        Check(tv.Second == live, "pre-existing live offer picked for Beside");
        liveOffer = null; Go(400);
        Check(tv.Second != live, "pre-existing live offer cleared on disconnect");
        // M1 (case C): offer disappears right after first Fight() lookup during Arranged()
        tv.Arranged(TvBoth.One); tv.Tune(ch1);
        int fightCalls = 0; tv.Fight = () => ++fightCalls == 1 ? live : null;
        tv.Arranged(TvBoth.Beside); Go(400);
        Check(tv.Second != live, "transient offer during Arranged() still cleans up on disconnect");
        // M1 (case D): null initial Fight() snapshot in Arranged() does not trigger a second lookup
        tv.Arranged(TvBoth.One); tv.Tune(ch1);
        int nullFirstCalls = 0; tv.Fight = () => ++nullFirstCalls == 1 ? null : live;
        tv.Arranged(TvBoth.Beside);
        Check(nullFirstCalls == 1, "Arranged() uses single Fight() snapshot even when null");
        tv.Fight = () => null; tv.Remove(live);
        // H3: non-custom sources never mute match music; only active custom YouTube music plays in-match
        tv.Move(TvPlace.Wall); tv.InMatches(true);
        ch1.Playing = true; tv.Tune(ch1); tv.StageSelect(false);
        Check(!tv.CustomMusic && !tv.MatchUsesTv, "unpicked stage with non-custom source does not mute game music");
        tv.StageSelect(true);
        Check(!tv.MatchUsesTv, "picked stage with non-custom source does not mute game music without audible replacement");
        tv.InMatches(false); Check(!tv.MatchUsesTv, "Matches off uses game music");
        tv.InMatches(true); ch1.Playing = false; tv.StageSelect(false);
        // H3: YouTube browser trouble mid-match restores game music to 100 without manual TV restart
        copied = "https://youtu.be/" + A; tv.Paste(); Go(300);
        var activePage = pages[^1];
        activePage.Says("{\"is\":\"ready\"}"); activePage.Says("{\"is\":\"title\",\"id\":\"" + A + "\",\"title\":\"Match track\"}");
        Go(400); Check(Music() == 0, "YouTube playback mutes game music");
        Go(250, false, 1); Check(Music() == 0 && !activePage.Gone, "YouTube stays audio-only in match");
        activePage.Trouble = "browser exited";
        Go(500, false, 2);
        Check(Music() == 100 && activePage.Gone, "YouTube browser trouble mid-match restores game music to 100");
        tv.Move(TvPlace.Wall); Go(100);
        Check(tv.Place == TvPlace.Wall && tv.Both == TvBoth.One && tv.Second == null, "B back returns to Wall single-channel");
        tv.Remove(ch1);
        tv.Step(0, false, 0);
    }

    static void Web()
    {
        const string page = "<!doctype html><body style='margin:0;background:#000'><canvas id=c width=640 height=360></canvas><script>const g=c.getContext('2d');let n=0,k='#0000ff';chrome.webview.addEventListener('message',e=>{k=e.data.colour;chrome.webview.postMessage(JSON.stringify({is:'got'}))});(function f(){n++;g.fillStyle=k;g.fillRect(0,0,640,360);g.fillStyle='#fff';g.fillRect(n%600,300,40,40);requestAnimationFrame(f)})();chrome.webview.postMessage(JSON.stringify({is:'ready',focus:document.hasFocus()}))</script>";
        string folder = Path.Combine(Path.GetTempPath(), "osf tv test " + Environment.ProcessId);
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var heard = new List<string>();
        var before = GetForegroundWindow();
        using (var web = new TvWeb(folder, page, () => 33, heard.Add))
        {
            void Wait(int ms, Func<bool> until) { long end = Environment.TickCount64 + ms; while (Environment.TickCount64 < end && !until()) { Application.DoEvents(); Thread.Sleep(2); } }
            Wait(20000, () => web.Newest != null && heard.Count > 0 || web.Trouble.Length > 0);
            Check(web.Newest is { Wide: 640, High: 360 } && web.Trouble == "", "the unseen browser gives pictures of 640 x 360 " + web.Trouble + (web.Newest is { } w ? w.Wide + " x " + w.High : "none"));
            Check(heard.Count > 0 && heard[0].Contains("ready"), "the page is heard");
            if (web.Newest != null)
            {
                int from = web.Newest.Serial; Wait(3000, () => false); int n = web.Newest!.Serial - from;
                Console.WriteLine($"note {n / 3.0:0.0} pictures a second"); Check(n > 30, "they move");
                web.Tell("{\"colour\":\"#ff0000\"}"); Wait(2000, () => web.Newest.Bgra[2] > 200); Check(web.Newest.Bgra[2] > 200 && web.Newest.Bgra[0] < 60, "it does what it is told");
            }
            Check(GetForegroundWindow() == before && Form.ActiveForm == null, "it took no focus");
            uint pid = (uint)Environment.ProcessId; int seen = 0; EnumWindows((h, _) => { GetWindowThreadProcessId(h, out uint p); if (p == pid && IsWindowVisible(h)) { seen++; var name = new System.Text.StringBuilder(200); GetClassName(h, name, 200); GetWindowRect(h, out var r); Console.WriteLine($"note a window: {name} {r} style {GetWindowLong(h, -16):x} {GetWindowLong(h, -20):x} parent {GetAncestor(h, 1)}"); } return true; }, 0); Check(seen == 0, "no window of it is there");
        }
        Thread.Sleep(1500);
        try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("note its folder is still held: " + folder); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder name, int most);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int what);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint what);
    record struct Rect(int Left, int Top, int Right, int Bottom);
    delegate bool Each(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(Each each, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    static void Pictures(string folder)
    {
        Directory.CreateDirectory(folder);
        var s = new TvScores(); s.Watch(1, 0, Near.Scene.None, new Dictionary<int, string> { [0] = "Player One", [1] = "Player Two", [2] = "Player Three" });
        s.Watch(1, 2, Fight(2, 0), new Dictionary<int, string> { [0] = "Player One", [1] = "Player Two" }); s.Watch(1, 3, Near.Scene.None, new Dictionary<int, string>()); s.Start();
        var p = s.Newest!;
        using var film = new Bitmap(p.Wide, p.High, PixelFormat.Format32bppArgb);
        for (int y = 0; y < p.High; y++) for (int x = 0; x < p.Wide; x++) film.SetPixel(x, y, Color.FromArgb(BitConverter.ToInt32(p.Bgra, (y * p.Wide + x) * 4)));
        film.Save(Path.Combine(folder, "scores.png"));
        using var all = new Bitmap(1920, 1080); using var g = Graphics.FromImage(all); g.Clear(Color.FromArgb(30, 120, 130));
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        void Put(Image i, float x, float y, float w, float h) => g.DrawImage(i, 960 + x - w / 2, 540 - y - h / 2, w, h);
        Put(film, -57, 415, 416, 234); using (var b = Tv.Around()) Put(b, -57, 390, 640, 300); Put(film, 728, -200, 400, 225);
        all.Save(Path.Combine(folder, "arena.png"));
    }
}
