// SPDX-License-Identifier: GPL-3.0-or-later
// The notification sounds: read from a real game (args[0]; it is only read), which file is played, and who counts as "came online".
using OpenSmash.FriendsCore;

static class SoundTests
{
    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }

    // a WAV's seconds and its loudest sample
    static (double Seconds, int Peak) Look(string file)
    {
        var b = File.ReadAllBytes(file);
        int rate = BitConverter.ToInt32(b, 24), peak = 0;
        for (int i = 44; i + 1 < b.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(b, i)));
        return ((b.Length - 44) / 2.0 / rate, peak);
    }

    public static int Run(string game, string addon)
    {
        string box = Path.Combine(Path.GetTempPath(), "friends sounds " + Guid.NewGuid().ToString("N")[..6]), sounds = Path.Combine(box, "sounds");
        Directory.CreateDirectory(box);
        try
        {
            Check(Sounds.Find(box, Sounds.Invite) == "", "without anything the sound inside Friends is played");
            Check(!Sounds.Make(Path.Combine(box, "no game"), addon, box, "") && !Directory.Exists(sounds), "no game: nothing is made, nothing breaks");
            string settings = Path.Combine(box, "s.json");
            Check(Sounds.Zelda(settings) == "", "no Ocarina of Time: none is found");
            foreach (var bad in new[] { "{", "[]", "{\"Out\":5}", "{\"Out\":\"Z:\\\\nowhere\"}" }) { File.WriteAllText(settings, bad); Check(Sounds.Zelda(settings) == "", "a settings file like " + bad + " finds none"); }

            string race = Path.Combine(box, "race"), exe = Path.Combine(race, "mkw.exe"), files = Environment.GetEnvironmentVariable("MKW_ROMFS") ?? "";
            Directory.CreateDirectory(Path.Combine(race, "own", "Sound", "Resource"));
            Check(Sounds.KartFiles(exe) == "" && Sounds.KartFiles("") == "", "no Mario Kart settings: no files");
            File.WriteAllText(Path.Combine(race, "mkw.ini"), "x = 1\nromfs = own\n");
            Check(Sounds.KartFiles(exe) == Path.Combine(race, "own"), "mkw.ini names Mario Kart's files");
            Check(!Sounds.MakeKart(game, addon, box, exe) && Sounds.Find(box, Sounds.Kart(Sounds.Invite)) == "", "files without sounds: the usual sound");
            if (!Directory.Exists(files)) Console.WriteLine("Mario Kart's sounds: not tested (MKW_ROMFS)");
            else
            {
                File.WriteAllText(Path.Combine(race, "mkw.ini"), "romfs = " + files);
                Check(Sounds.MakeKart(game, addon, box, exe), "Mario Kart's sounds are made");
                foreach (var what in new[] { Sounds.Invite, Sounds.Online, Sounds.Opened, Sounds.Request, Sounds.Message, Sounds.Select, Sounds.Back })
                {
                    string file = Sounds.Find(box, Sounds.Kart(what));
                    var (long_, peak) = file.Length > 0 ? Look(file) : default;
                    Check(file == Path.Combine(box, "kart", "sounds", what + ".wav") && long_ is > .1 and < 2 && peak is > 9000 and < 20000, "Mario Kart " + what + ": " + long_.ToString("0.00") + " s, loudest " + peak);
                }
                Directory.Delete(Path.Combine(box, "kart"), true);
            }

            if (!File.Exists(Path.Combine(game, "dump", "modules", "romfs.cfg"))) { Console.WriteLine("sounds of a real game: not tested, no game is set up in that folder"); return _bad; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Check(Sounds.Make(game, addon, box, ""), "Smash's sounds are made (" + clock.Elapsed.TotalSeconds.ToString("0.0") + " s)");
            foreach (var (what, seconds) in new[] { (Sounds.Invite, 1.15), (Sounds.Online, .92), (Sounds.Message, .3), (Sounds.Call, .64), (Sounds.Request, 1.65), (Sounds.Info, .54) })
            {
                string file = Sounds.Find(box, what);
                var (long_, peak) = file.Length > 0 ? Look(file) : default;
                Check(file == Path.Combine(sounds, what + ".wav") && Math.Abs(long_ - seconds) < .06 && peak > 5000, what + ": " + long_.ToString("0.00") + " s, loudest " + peak);
            }
            clock.Restart();
            Check(Sounds.Make(game, addon, box, "") && clock.Elapsed.TotalSeconds < .5, "made once: the next start does nothing");
            string zelda = Sounds.Zelda();
            if (zelda.Length == 0) Console.WriteLine("Navi: not tested, no Ocarina of Time on this PC");
            else
            {
                var before = File.GetLastWriteTimeUtc(Path.Combine(sounds, "invite.wav"));
                Check(Sounds.Make(game, addon, box, zelda) && Sounds.Find(box, Sounds.Message) == Path.Combine(sounds, "navi.wav") && File.GetLastWriteTimeUtc(Path.Combine(sounds, "invite.wav")) == before, "with Ocarina of Time, messages are Navi's; the rest is not made again");
                var (long_, peak) = Look(Path.Combine(sounds, "navi.wav"));
                Check(Math.Abs(long_ - 1.3) < .15 && peak is > 15000 and < 32000, "Hey! Listen!: " + long_.ToString("0.00") + " s, loudest " + peak);
            }
            Check(!Directory.GetFiles(sounds, "*.part").Any(), "no half-written file stays");
            File.WriteAllText(Path.Combine(box, "notify.mp3"), "");
            Check(Sounds.Find(box, Sounds.Invite).EndsWith("notify.mp3"), "the player's own notify.mp3 goes before the games'");
            File.WriteAllText(Path.Combine(box, "invite.wav"), "");
            Check(Sounds.Find(box, Sounds.Invite) == Path.Combine(box, "invite.wav") && Sounds.Find(box, Sounds.Call).EndsWith("notify.mp3"), "their own invite.wav is for invites only, and goes before that");

            var a = new Arrivals();
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            Check(!a.Came("x", false, t) && !a.Came("x", true, t.AddSeconds(20)), "who is there when Friends starts is not announced");
            Check(!a.Came("x", false, t.AddMinutes(1)) && !a.Came("x", false, t.AddMinutes(2)) && !a.Came("x", true, t.AddMinutes(3)), "nor who was gone for two minutes");
            Check(!a.Came("x", false, t.AddMinutes(10)) && a.Came("x", true, t.AddMinutes(14)) && !a.Came("x", true, t.AddMinutes(15)), "who comes after some minutes is, once");
            Check(!a.Came("y", true, t.AddMinutes(30)), "nor a friend who was just added");
        }
        finally { try { Directory.Delete(box, true); } catch (IOException) { } }
        Console.WriteLine(_bad == 0 ? "sounds: ALL PASS" : "sounds: " + _bad + " FAILED");
        return _bad;
    }
}
