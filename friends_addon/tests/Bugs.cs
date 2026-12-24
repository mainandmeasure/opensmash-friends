// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using OpenSmash.FriendsCore;

static class BugTests
{
    public static void Run(Action<bool, string> check)
    {
        const string id = "20261223-235959-0123ABCD";
        string hash = BugWords.Hash(SHA256.HashData(Array.Empty<byte>()));
        int piece = BugWords.Piece;
        BugWords.Item Note(int size = 0) => new(15, size, hash);
        BugWords.Item File(int type, int size) => new(type, size, hash);
        BugWords.Item[] Notes() => Enumerable.Range(0, 4).Select(_ => Note()).ToArray();
        BugWords.Offer? Offer(params BugWords.Item[] files) => BugWords.Make(id, Notes().Concat(files));

        check(BugWords.ValidId(id), "bug id");
        check(!BugWords.ValidId("20260230-235959-0123ABCD"), "bug rejects impossible date");
        check(!BugWords.ValidId("20261223-240000-0123ABCD"), "bug rejects impossible time");
        check(!BugWords.ValidId(id + "\n"), "bug rejects trailing newline");
        check(!BugWords.ValidId("../" + id), "bug rejects folder in id");
        check(!BugWords.ValidId(id.ToLowerInvariant()), "bug canonical id");
        check(BugWords.ValidTicket(new string('F', 32)), "bug ticket");
        check(!BugWords.ValidTicket(new string('F', 31)), "bug short ticket");
        check(!BugWords.ValidTicket(new string('F', 32) + "\n"), "bug ticket newline");

        string[] extensions =
        {
            ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
            ".txt", ".log", ".mp4", ".webm", ".zip"
        };
        for (int i = 0; i < extensions.Length; i++)
        {
            string ext = extensions[i];
            check(BugWords.TypeOf(ext.ToUpperInvariant()) == i, "bug extension " + ext);
            check(BugWords.Picture(ext) == (i < 6), "bug picture " + ext);
            check(BugWords.Name(4, i) == "1" + ext, "bug safe name " + ext);
        }
        foreach (string bad in new[] { "", ".exe", "png", ".png.exe", "../x.png", ".zip\n", ".txt:evil", ".jpg " })
            check(BugWords.TypeOf(bad) == -1, "bug rejects unsafe extension " + bad);

        check(BugWords.Name(0, 15) == "bug.txt" && BugWords.Name(1, 15) == "report.txt" &&
            BugWords.Name(2, 15) == "game.txt" && BugWords.Name(3, 15) == "friends.txt", "bug note names");
        check(BugWords.Name(9, 8) == "6.mp4", "bug sixth file name");
        foreach (var (index, type) in new[] { (-1, 0), (0, 0), (4, 15), (10, 0), (4, -1), (4, 11) })
        {
            bool rejected = false;
            try { BugWords.Name(index, type); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            check(rejected, "bug invalid name index or type");
        }

        var none = Array.Empty<(int, long)>();
        check(BugWords.Limits(4000, none) == null, "bug text at limit");
        check(BugWords.Limits(4001, none) != null, "bug text over limit");
        check(BugWords.Limits(-1, none) != null, "bug negative text length");
        check(BugWords.Limits(0, Enumerable.Repeat((0, 1L), 6)) == null, "bug six files");
        check(BugWords.Limits(0, Enumerable.Repeat((0, 1L), 7)) != null, "bug seven files");
        check(BugWords.Limits(0, new[] { (0, -1L) }) != null, "bug negative file size");
        check(BugWords.Limits(0, new[] { (0, long.MaxValue) }) != null, "bug huge file");
        check(BugWords.Limits(0, new[] { (11, 1L) }) != null, "bug unknown file type");
        check(BugWords.Limits(0, new[] { (0, BugWords.FileMax + 1L) }) != null, "bug over 8 MB");
        check(BugWords.Limits(0, Enumerable.Repeat((0, (long)BugWords.FileMax), 2)) == null,
            "bug exactly 16 MB");
        check(BugWords.Limits(0, new[] { (0, (long)BugWords.FileMax), (1, (long)BugWords.FileMax), (2, 1L) }) != null,
            "bug over 16 MB");

        check(BugWords.Make(id, Notes().Take(3)) == null, "bug missing note");
        check(BugWords.Make(id, Notes().Prepend(File(1, 1))) == null, "bug wrong note type");
        check(BugWords.Make(id, Notes().Select((n, i) => i == 0 ? Note(32769) : n)) == null,
            "bug oversized description");
        check(Offer(File(15, 1)) == null, "bug note disguised as file");
        check(Offer(File(0, BugWords.FileMax + 1)) == null, "bug oversized offered file");
        check(Offer(File(0, BugWords.FileMax), File(1, BugWords.FileMax), File(2, 1)) == null,
            "bug oversized offer total");
        check(Offer(Enumerable.Repeat(File(0, 0), 7).ToArray()) == null, "bug offer seven files");
        check(Offer(new BugWords.Item(0, 1, new string('A', 42))) == null, "bug short hash");
        check(Offer(new BugWords.Item(0, 1, new string('A', 42) + "B")) == null,
            "bug noncanonical hash padding bits");

        var offer = Offer(File(0, piece * 2 + 1), File(8, 0), File(10, 1),
            File(6, 1), File(7, 2), File(9, 3))!;
        check(offer != null, "bug full offer");
        if (offer == null) return;
        check(offer.Text.Length <= BugWords.WordMax && 4 * ((offer.Text.Length + 2) / 3) <= 750,
            "bug offer packet budget");
        var read = BugWords.ReadOffer(offer.Text);
        check(read != null && read.Id == id && read.Ticket == offer.Ticket &&
            read.Files.SequenceEqual(offer.Files), "bug offer round trip");
        check(BugWords.ReadOffer(offer.Text + "\n") == null, "bug offer newline");
        check(BugWords.ReadOffer(offer.Text[..^1]) == null, "bug truncated offer");
        check(BugWords.ReadOffer(offer.Text.Replace(id, "../" + id)) == null, "bug path in offer");
        check(BugWords.ReadOffer(offer.Text[..27] + "E" + offer.Text[28..]) == null, "bug wrong note tag");
        check(BugWords.ReadOffer(offer.Text[..28] + "FFFFFF" + offer.Text[34..]) == null,
            "bug excessive note size on wire");
        check(BugWords.ReadOffer(new string('A', 10000)) == null, "bug huge offer");
        check(Offer(File(0, 1))!.Ticket != Offer(File(0, 2))!.Ticket, "bug ticket binds size");
        check(Offer(File(0, 1))!.Ticket != Offer(File(1, 1))!.Ticket, "bug ticket binds type");
        check(Offer(File(0, 1))!.Ticket != Offer(new BugWords.Item(0, 1,
            BugWords.Hash(SHA256.HashData(new byte[] { 1 }))))!.Ticket, "bug ticket binds hash");

        string ticket = offer.Ticket;
        var q = BugWords.ReadQuery($"q.{ticket}.4.0");
        check(q != null && q.File == 4 && q.Page == 0 && q.Ticket == ticket, "bug query");
        foreach (string bad in new[] { $"q.{ticket}.4.-1", $"q.{ticket}.4.00", $"q.{ticket}.10.0",
            $"q.{ticket}.4.0\n", $"q.{ticket}.4.1000000", $"q.{ticket}.4.٠" })
            check(BugWords.ReadQuery(bad) == null, "bug bad query");
        check(BugWords.ReadDone("d." + ticket) == ticket, "bug done");
        check(BugWords.ReadDone("d." + ticket + ".") == null, "bug bad done");

        string prefix = $"p.{ticket}.4.";
        byte[] bytes = Enumerable.Range(0, piece).Select(i => (byte)i).ToArray();
        string word = prefix + "0." + Convert.ToBase64String(bytes);
        var data = BugWords.ReadData(word);
        check(data != null && data.Bytes.SequenceEqual(bytes) && BugWords.Fits(offer, data),
            "bug piece round trip");
        check(word.Length <= BugWords.WordMax && 4 * ((word.Length + 2) / 3) <= 750,
            "bug piece packet budget");
        check(BugWords.Fits(offer, BugWords.ReadData(prefix + "2.AQ==")!), "bug last byte");
        check(!BugWords.Fits(offer, BugWords.ReadData(prefix + "0.AQ==")!), "bug short middle piece");
        check(!BugWords.Fits(offer, BugWords.ReadData(prefix + "3.AQ==")!), "bug past last piece");
        check(!BugWords.Fits(offer, BugWords.ReadData($"p.{ticket}.5.0.AQ==")!), "bug empty file piece");
        check(!BugWords.Fits(offer, new BugWords.Data(new string('0', 32), 4, 0, bytes)),
            "bug other offer's piece");
        check(!BugWords.Fits(offer, new BugWords.Data(ticket, -1, 0, bytes)), "bug negative file index");
        foreach (string bad in new[] { "0.", "00.AQ==", "-1.AQ==", "0.AQ=", "0.AR==",
            "0.A Q==", "0.AQ==\n", "0.AQ===", "0." + Convert.ToBase64String(new byte[piece + 1]) })
            check(BugWords.ReadData(prefix + bad) == null, "bug invalid piece");

        var empty = File(0, 0);
        check(empty.Count == 0 && empty.MapSize == 0 && BugWords.PageSize(empty, 0) == 0,
            "bug empty file needs no pieces");
        var shortFile = File(0, piece * 8 + 1);
        check(shortFile.Count == 9 && shortFile.MapSize == 2 && shortFile.Length(8) == 1,
            "bug bitmap rounds up");
        check(shortFile.Length(-1) == 0 && shortFile.Length(9) == 0, "bug piece bounds");
        var bits = new byte[shortFile.MapSize];
        foreach (int n in new[] { 8, 0, 7, 0 }) BugWords.Mark(bits, n);
        check(bits.SequenceEqual(new byte[] { 129, 1 }), "bug bitmap bit order and duplicate");
        check(!BugWords.Has(bits, -1) && !BugWords.Has(bits, 16), "bug bitmap bounds");
        string saved = "m." + Convert.ToHexString(bits);
        var restored = BugWords.ReadMap(saved, shortFile, 0);
        check(restored != null && BugWords.Missing(shortFile, 0, restored).SequenceEqual(Enumerable.Range(1, 6)),
            "bug resume skips received pieces");
        check(BugWords.ReadMap("m.81FF", shortFile, 0) == null, "bug rejects unused bits");
        check(BugWords.ReadMap("m.81", shortFile, 0) == null, "bug rejects truncated bitmap");
        check(BugWords.ReadMap("m.8101\n", shortFile, 0) == null, "bug rejects bitmap newline");
        check(BugWords.ReadMap("m.8101", shortFile, 1) == null, "bug rejects extra bitmap page");

        int boundary = BugWords.PageBytes * 8;
        var large = File(0, piece * boundary + 1);
        check(BugWords.PageSize(large, 0) == BugWords.PageBytes && BugWords.PageSize(large, 1) == 1,
            "bug bitmap page boundary");
        check(BugWords.PageSize(large, int.MaxValue) == 0 && BugWords.PageSize(large, -1) == 0,
            "bug invalid bitmap page");
        check(BugWords.Missing(large, 1, new byte[1]).SequenceEqual(new[] { boundary }),
            "bug resume page offset");
        check(!BugWords.Missing(large, 1, new byte[] { 1 }).Any(), "bug last page complete");
        check(!BugWords.Missing(large, 0, Enumerable.Repeat((byte)255, BugWords.PageBytes).ToArray()).Any(),
            "bug full first page");
    }

    /// <summary>a whole report from a player's PC to the maker's: two real engines, this test carries what they send. The way is cut once.</summary>
    public static void Transfer(Action<bool, string> check)
    {
        foreach (var (k, v) in new[] { ("ROUTER", "off"), ("STEAM", "off"), ("REPORTS", "0") }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
        string box = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "friends bugs " + Guid.NewGuid().ToString("N")[..6]);
        void Put(string f, string text) { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f)!); System.IO.File.WriteAllText(f, text); }
        string In(params string[] p) => System.IO.Path.Combine(p.Prepend(box).ToArray());
        int port = 47000 + Random.Shared.Next(500), port2 = port + 600;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var q = key.ExportParameters(false).Q;
        string known = Convert.ToBase64String(new byte[8].Concat(q.X!).Concat(q.Y!).ToArray());
        foreach (string who in new[] { "player", "maker" })
        {
            Put(In(who, "game", "version.txt"), "0.6.3"); Put(In(who, "game", "config", "version.ini"), "1"); Put(In(who, "game", "build", "play.log"), "[net] ldn: state 1 -> 2\n[net] chat Secretname: hello\n");
            Put(In(who, "data", "friends.json"), "{\"Version\":2,\"Ports\":false,\"Logs\":false,\"LogsTold\":true,\"List\":[{\"Name\":\"" + (who == "player" ? "Maker One" : "Player Two") + "\",\"Code\":\"" + Friends.RoomCode(System.Net.IPAddress.Parse(who == "player" ? "127.0.0.2" : "127.0.0.3"), 39420) + "\"}]}");
        }
        Put(In("maker", "data", "owner.key"), Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
        Put(In("maker", "game", "netplay_address.txt"), "Your room code: " + Friends.RoomCode(System.Net.IPAddress.Parse("127.0.0.2"), 39420) + "\n");
        byte[] video = new byte[700_000]; new Random(5).NextBytes(video);
        System.IO.File.WriteAllBytes(In("clip.mp4"), video); Put(In("note.txt"), "a note");

        using var beside = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("127.0.0.2"), port));    // the maker, as the player's PC sees them
        using var other = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("127.0.0.3"), port2));   // the player, as the maker's does
        bool over = false, cut = false; int parts = 0;
        void Carry(System.Net.Sockets.UdpClient from, System.Net.Sockets.UdpClient to, int at) => System.Threading.Tasks.Task.Run(async () =>
        {
            while (!over) try
            {
                var r = await from.ReceiveAsync();
                string raw = System.Text.Encoding.ASCII.GetString(r.Buffer); if (raw.StartsWith("OSF3 bug ")) parts++; if (Environment.GetEnvironmentVariable("BUGS_SEEN") == "1") Console.WriteLine(Environment.TickCount64 % 1000000 + " " + at + " " + r.Buffer.Length + " " + raw[..Math.Min(60, raw.Length)]);
                if (!cut) to.Send(r.Buffer, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, at));
            }
            catch (System.Net.Sockets.SocketException) { } catch (ObjectDisposedException) { return; }
        });
        Carry(beside, other, port2); Carry(other, beside, port);
        var home = new ReportTests.Home(); var shell = new ReportTests.Shell(); var shell2 = new ReportTests.Shell();
        var a = home.Get(() => new Engine(In("player", "game"), In("player", "data"), shell, port) { Net = new NetCheck { Result = "ok" }, MakerKey = known });
        var b = home.Get(() => new Engine(In("maker", "game"), In("maker", "data"), shell2, port2) { Net = new NetCheck { Result = "ok" }, MakerKey = known });
        bool Until(Func<bool> what, double seconds) { for (int i = 0; i < seconds * 5; i++) { if (i % 10 == 0) home.Get(() => { a.Tick(); b.Tick(); return 0; }); if (what()) return true; System.Threading.Thread.Sleep(200); } return what(); }

        check(!Until(() => System.IO.Directory.Exists(In("player", "data", "bugs")) || parts > 0, 2), "bug: nothing goes out by itself");
        var (kept, why) = home.Get(() => a.KeepBugAsync(new BugDraft { Text = "It broke\nhere", Files = new() { In("clip.mp4"), In("note.txt") }, Event = "" })).Result;
        check(kept, "bug: kept " + why);
        bool goes = Until(() => parts > 300, 25); check(goes, "bug: it goes to the maker, also with session logs off"); if (!goes) { Console.WriteLine("  parts: " + parts + " broke: " + home.Broke + " said: " + home.Get(() => a.View().Message)); over = true; home.Get(() => { a.Dispose(); b.Dispose(); return 0; }); return; }
        cut = true; Until(() => false, 4); cut = false; int before = parts;
        check(shell2.Bugs.Count == 0, "bug: cut off half way, nothing is said to have come");
        check(Until(() => shell2.Bugs.Count == 1, 45), "bug: it goes on by itself and arrives, " + parts + " packets, " + before + " before the cut");
        string folder = shell2.Bugs.Count == 0 ? "" : shell2.Bugs[0].Split('|')[1];
        check(folder.Length > 0 && shell2.Bugs[0].StartsWith("Player Two|") && System.IO.File.ReadAllBytes(System.IO.Path.Combine(folder, "1.mp4")).SequenceEqual(video) && System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "bug.txt")).Contains("It broke") && System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "2.txt")) == "a note", "bug: every byte is there");
        check(folder.Length > 0 && !System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "game.txt")).Contains("Secretname") && System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "game.txt")).Contains("state 1 -> 2"), "bug: the game's log goes with it, without names");
        check(Until(() => System.IO.Directory.GetDirectories(In("player", "data", "bugs")).Length == 0, 10), "bug: it is gone from the player's PC");
        check(home.Broke == "", "bug: no error " + home.Broke);
        over = true; home.Get(() => { a.Dispose(); b.Dispose(); return 0; });
        try { System.IO.Directory.Delete(box, true); } catch (System.IO.IOException) { }
    }
}
