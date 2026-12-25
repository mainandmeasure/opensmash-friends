// The layer that keeps a game's working version around an update: made-up OpenSmash, Mario Kart and Mario Tennis folders.
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenSmash.FriendsCore;

static class KeepTests
{
    static int bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }

    static byte[] List(int number, params (string Game, string Version, string Commit, bool Ok, string Friends)[] all) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        name = TriedList.App, number,
        games = all.GroupBy(a => a.Game).ToDictionary(g => g.Key, g => g.Select(a => new { version = a.Version, commit = a.Commit, ok = a.Ok, friends = a.Friends }).ToArray()),
    });

    public static int Run()
    {
        string box = Path.Combine(Path.GetTempPath(), "friends keep " + Environment.ProcessId);
        try
        {
            Check(Keeps.Newer("v0.6.4", "0.6.3") && Keeps.Newer("0.6.4", "0.6.4-rc.4") && Keeps.Newer("0.6.4-rc.4", "0.6.4-rc.3") && Keeps.Newer("0.6.4-rc.1", "0.6.3") && !Keeps.Newer("0.6.3", "0.6.3") && !Keeps.Newer("main", "0.6.3") && !Keeps.Newer("0.6.4", ""), "which version is newer");
            Signatures(box);
            foreach (string id in new[] { "smash", "kart", "tennis" }) Game(id, Path.Combine(box, id));
            Smash(Path.Combine(box, "rules"));
        }
        finally { try { Directory.Delete(box, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad;
    }

    static void Signatures(string box)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), addon = Path.Combine(box, "addon"), dir = Path.Combine(box, "data");
        string Sign(ECDsa k, byte[] d) => Convert.ToBase64String(k.SignData(d, HashAlgorithmName.SHA256));
        byte[] list = List(5, ("smash", "0.6.4", "abc", true, "3.7.0")), changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(list).Replace("abc", "abd"));
        Check(TriedList.Read(list, Sign(key, list), new[] { pub }) is { Number: 5 } l && l.Of("smash", "v0.6.4") is { Ok: true, Commit: "abc" } && l.Of("kart", "0.6.4") == null && l.Of("smash", "0.6.5") == null, "a signed list is read");
        Check(TriedList.Read(list, Sign(other, list), new[] { pub }) == null && TriedList.Read(changed, Sign(key, list), new[] { pub }) == null && TriedList.Read(list, "no", new[] { pub }) == null, "somebody else's, a changed one and one without a signature are not");
        Directory.CreateDirectory(addon); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(addon, "update_source.json"), "{\"repo\":\"a/b\",\"keys\":[\"" + pub + "\"]}");
        File.WriteAllBytes(Path.Combine(addon, TriedList.File), List(7));
        File.WriteAllBytes(Path.Combine(dir, TriedList.File), list); File.WriteAllText(Path.Combine(dir, TriedList.Sig), Sign(key, list));
        Check(TriedList.Here(addon, dir)?.Number == 7, "the package's own list is newer: that one counts");
        byte[] nine = List(9); File.WriteAllBytes(Path.Combine(dir, TriedList.File), nine);
        Check(TriedList.Here(addon, dir)?.Number == 7, "a loaded list that does not fit its signature does not count");
        File.WriteAllText(Path.Combine(dir, TriedList.Sig), Sign(key, nine));
        Check(TriedList.Here(addon, dir)?.Number == 9, "a newer loaded list counts");
    }

    static void Game(string id, string root)
    {
        // a game of another shape for each: where its program is, where its saves are
        var (program, saves, exe) = id switch { "smash" => ("runtime", "save", "build/game.exe"), "kart" => ("native", "user", "mkw.exe"), _ => ("source", "players", "tennis.exe") };
        string At(string p) => Path.Combine(root, p.Replace('/', '\\'));
        void Put(string p, string t) { Directory.CreateDirectory(Path.GetDirectoryName(At(p))!); File.WriteAllText(At(p), t); }
        string Get(string p) => File.Exists(At(p)) ? File.ReadAllText(At(p)) : "";
        bool runs = false; string broken = "";
        KeepRules Rules() => new()
        {
            Id = id, Folder = root, Whole = new[] { program }, Never = p => p.StartsWith("romfs") || p.EndsWith("session.dat"), Player = p => p.StartsWith(saves + "/") || p == "settings.ini",
            Is = () => (Get("version.txt"), Get("commit.txt")), Unfinished = () => File.Exists(At("half")), Check = () => broken.Length > 0 && Get("version.txt") != "1.0.0" ? broken : "", Runs = () => runs, Drop = () => File.Delete(At("half")),
        };
        Keeper New() => new(Rules());
        void Update(string version, string commit)
        {
            Put("version.txt", version); Put("commit.txt", commit); Put(exe, "game " + version); Put(program + "/one.c", "one " + version); Put(program + "/new.c", "new " + version); File.Delete(At(program + "/gone.c"));
        }
        void First()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Put("version.txt", "1.0.0"); Put("commit.txt", "aaa"); Put(exe, "game 1.0.0"); Put(program + "/one.c", "one 1.0.0"); Put(program + "/gone.c", "only in 1.0.0");
            Put(saves + "/progress.sav", "level 1"); Put("settings.ini", "sound=1"); Put("friends_mod/ours.dll", "ours"); Put("romfs/big.bin", "the game's data"); Put(saves + "/session.dat", "who I am");
            broken = ""; runs = false;
        }
        bool AsBefore() => Get(exe) == "game 1.0.0" && Get(program + "/one.c") == "one 1.0.0" && Get(program + "/gone.c") == "only in 1.0.0" && !File.Exists(At(program + "/new.c")) && Get("version.txt") == "1.0.0" && Get("commit.txt") == "aaa" && Get("friends_mod/ours.dll") == "ours";
        var good = TriedList.Parse(List(1, (id, "1.1.0", "bbb", true, "3.7.0"), (id, "1.2.0", "ccc", false, "3.7.0")))!;

        First(); var k = New();
        Check(k.Ask(good, "3.7.0") == "" && !Directory.Exists(At(Keeper.Folder)), id + ": nothing new, nothing is kept");
        k.M.Latest = "v1.3.0"; Check(k.Ask(good, "3.7.0") == "hold" && k.Ask(null, "3.7.0") == "hold", id + ": a version nobody tried is held, also without any list");
        k.M.Latest = "v1.2.0"; Check(k.Ask(good, "3.7.0") == "no", id + ": one that is known not to work stays out");
        k.M.Latest = "v1.1.0"; Check(k.Ask(good, "3.6.1") == "hold", id + ": one that needs a newer Friends is held");
        Check(k.Ask(good, "3.7.0") == "wait", id + ": a good one waits until the version that works is kept");
        runs = true; Check(k.Save() == "the game is open", id + ": nothing is copied beside a running game"); runs = false;
        Check(k.Save() == "" && k.Ask(good, "3.7.0") == "go", id + ": kept: now it may go in");
        string all = string.Join("\n", Directory.GetFiles(At(Keeper.Folder), "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check(!all.Contains("who I am") && !all.Contains("the game's data") && all.Contains("level 1"), id + ": saves are kept too, the account's session and the game's data are not copied");
        Check(!Directory.GetFiles(At(Keeper.Folder), "*.exe", SearchOption.AllDirectories).Any() && new DirectoryInfo(At(Keeper.Folder)).Attributes.HasFlag(FileAttributes.Hidden), id + ": what is kept is hidden and no second game");
        k.Begin("1.1.0"); Check(New().Settle(good) == "again", id + ": closed before anything went in: it may go on");

        // it works
        Update("1.1.0", "bbb"); Put(saves + "/progress.sav", "level 2"); k = New();
        Check(k.Settle(good) == "good" && Get(exe) == "game 1.1.0" && k.To("1.1.0")?.Version == "1.0.0", id + ": a good update stays, with a way back");
        Check(!k.Tidy(good, "3.7.0", DateTime.UtcNow.AddDays(6)) && k.M.Good != null, id + ": the way back is there for a week");
        // the player goes back
        Check(k.GoBack() && New().Settle(good) == "back" && AsBefore() && Get(saves + "/progress.sav") == "level 2" && Get(saves + "/session.dat") == "who I am" && Get("romfs/big.bin").Length > 0, id + ": GO BACK: the version before, with today's saves");
        k = New(); k.M.Latest = "1.1.0"; Check(k.Ask(good, "3.7.0") == "no" && Directory.GetFiles(At(Keeper.Folder + "/aside"), "new.c", SearchOption.AllDirectories).Length == 1, id + ": it is not pushed on the player again, and nothing was lost");

        // a week later
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "bbb"); k = New(); k.Settle(good);
        Check(k.Tidy(good, "3.7.0", DateTime.UtcNow.AddDays(8)) && !Directory.Exists(At(Keeper.Folder + "/files")) && Get(exe) == "game 1.1.0" && !New().GoBack(), id + ": after a week the kept files are gone, the game is not");

        // it does not work
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "bbb"); broken = "it closed again"; File.Delete(At(saves + "/progress.sav")); k = New();
        Check(k.Settle(good) == "back" && AsBefore() && Get(saves + "/progress.sav") == "level 1" && k.M.Said.Contains("back on 1.0.0"), id + ": an update that does not work is taken back; a save it deleted is there again");
        k.M.Latest = "1.1.0"; Check(k.Ask(good, "3.7.0") == "no", id + ": and it is not tried again");

        // something else came than what was tried
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "zzz"); Check(New().Settle(good) == "back" && AsBefore(), id + ": the same number built from something else is taken back");
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.3.0", "ddd"); k = New(); k.Settle(good); k = New(); k.M.Starts = 3; Check((AsBefore() || k.Settle(good) == "back") && AsBefore(), id + ": a version that came out meanwhile and was not tried is taken back");

        // stopped half way
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "bbb"); Put("half", ""); 
        Check(New().Settle(good) == "again", id + ": an update that stopped half way may go on"); k = New(); k.Begin("1.1.0"); k.Begin("1.1.0"); File.Delete(At("version.txt"));
        Check(New().Settle(good) == "back" && AsBefore() && !File.Exists(At("half")), id + ": after three times it is taken back, and is over");

        // the way back itself is stopped (a file in use), and goes on at the next start
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "bbb"); broken = "it closed again";
        using (new FileStream(At(program + "/one.c"), FileMode.Open, FileAccess.Read, FileShare.None)) Check(New().Settle(good).StartsWith("stuck a file is in use"), id + ": a file in use stops the way back, and it is said");
        Check(New().Settle(good) == "back" && AsBefore(), id + ": the next start finishes it");

        // a damaged copy
        First(); k = New(); k.M.Latest = "1.1.0"; k.Save(); k.Begin("1.1.0"); Update("1.1.0", "bbb"); broken = "it closed again";
        foreach (string f in Directory.GetFiles(At(Keeper.Folder + "/files"))) if (File.ReadAllText(f) == "one 1.0.0") File.WriteAllText(f, "one 1.0.X");
        Check(New().Settle(good) == "stuck the copy of that version is damaged" && Get(exe) == "game 1.1.0", id + ": a damaged copy is never put in place");
    }

    static void Smash(string root)
    {
        var r = Keeps.Smash(root);
        foreach (string p in new[] { "dump/modules/main", "config/session.dat", "netplay_id.txt", "build/nro/a.c", "build/main/manifest.tsv", "build/nro/lua2cpp_x/module.txt", "build/nro/objcache.json", "build/main/x.obj", "build/play.log", "friends_addon/core/Kart.cs", "OpenSmash.Launcher/bin/Release/OpenSmash.exe", "deps/llvm/bin/clang-cl.exe", "build/osf_try.exe" }) Check(r.Never(p), "OpenSmash: left alone: " + p);
        foreach (string p in new[] { "save/0123/save.bin", "config/launcher.ini", "mods/a/b.nro", "online_name.txt", "ReShade.ini", "build/OptiScaler.ini", "build/config/x.ini" }) Check(!r.Never(p) && r.Player(p), "OpenSmash: the player's: " + p);
        foreach (string p in new[] { "OpenSmash.exe", "build/ssbu.exe", "build/ssbu_game.dll", "build/build_commit.txt", "runtime/net.h", "tools/source_version.txt", "OpenSmash.Launcher/LauncherForm.cs", "build/plugins/a.dll" }) Check(!r.Never(p) && !r.Player(p), "OpenSmash: the program's: " + p);
    }
}
