// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed class BugDraft
    {
        public string Text = "";
        public List<string> Files = new();
        public string Event = "";
    }

    // o.<when>-<random>.<type><size><sha>...    -> ok or done
    // q.<ticket>.<file>.<page>                  -> m.<bits>
    // p.<ticket>.<file>.<piece>.<base64>        -> ok
    // d.<ticket>                                -> done
    //
    // The four notes come first, then the attachments in order. Sizes are
    // six hex digits, hashes are unpadded base64url. A set bit means received.
    // A ticket identifies the whole offer, including the hashes.
    public static class BugWords
    {
        public const int TextMax = 4000, FilesMax = 6;
        public const int MB = 1024 * 1024, FileMax = 8 * MB, TotalMax = 16 * MB;
        public const int PageBytes = 256, WordMax = 600;   // (the longest, a part with a number of six digits, has 564)
        public const long DiskMax = 500L * MB;

        // Leave room for TellAsync's second layer of base64.
        public static readonly int Piece = Math.Min(Reports.Part, 390);

        static readonly string[] Notes = { "bug.txt", "report.txt", "game.txt", "friends.txt" };
        static readonly int[] NoteMax = { 32 * 1024, MB, 8 * MB, MB };
        static readonly string[] Extensions =
        {
            ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
            ".txt", ".log", ".mp4", ".webm", ".zip"
        };

        const string IdPattern = @"[0-9]{8}-[0-9]{6}-[0-9A-F]{8}";
        const string TicketPattern = @"[0-9A-F]{32}";
        const string Number = @"(0|[1-9][0-9]{0,5})";

        public sealed record Item(int Type, int Size, string Hash)
        {
            public int Count => (Size + Piece - 1) / Piece;
            public int MapSize => (Count + 7) / 8;
            public int Length(int part) => part < 0 || part >= Count
                ? 0 : Math.Min(Piece, Size - part * Piece);
        }

        public sealed record Offer(string Id, string Ticket, Item[] Files, string Text)
        {
            public long Space => Files.Sum(f => (long)f.Size + f.MapSize) + Text.Length + 4096;
        }

        public sealed record Query(string Ticket, int File, int Page);
        public sealed record Data(string Ticket, int File, int Part, byte[] Bytes);

        public static int TypeOf(string extension) =>
            Array.FindIndex(Extensions, e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));

        public static bool Picture(string extension) => TypeOf(extension) is >= 0 and <= 5;

        public static string Name(int index, int type)
        {
            if (index is >= 0 and < 4 && type == 15) return Notes[index];
            if (index is >= 4 and < 10 && type >= 0 && type < Extensions.Length)
                return (index - 3).ToString(CultureInfo.InvariantCulture) + Extensions[type];
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        public static bool ValidId(string id) =>
            Regex.IsMatch(id, @"\A" + IdPattern + @"\z") &&
            DateTime.TryParseExact(id[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _);

        public static bool ValidTicket(string ticket) =>
            Regex.IsMatch(ticket, @"\A" + TicketPattern + @"\z");

        public static string Hash(byte[] digest)
        {
            if (digest.Length != 32) throw new ArgumentException("Expected SHA-256.");
            return Convert.ToBase64String(digest).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        static bool ValidHash(string hash)
        {
            if (!Regex.IsMatch(hash, @"\A[A-Za-z0-9_-]{43}\z")) return false;
            try
            {
                return Hash(Convert.FromBase64String(hash.Replace('-', '+').Replace('_', '/') + "=")) == hash;
            }
            catch (FormatException) { return false; }
        }

        public static string? Limits(int text, IEnumerable<(int Type, long Size)> files)
        {
            if (text < 0 || text > TextMax) return "Use at most 4000 characters.";
            int count = 0;
            long total = 0;
            foreach (var (type, size) in files)
            {
                if (++count > FilesMax) return "Choose at most 6 files.";
                if (type < 0 || type >= Extensions.Length) return "That kind of file cannot go with a report.";
                if (size < 0 || size > FileMax) return "Each file can be at most 8 MB.";
                if ((total += size) > TotalMax) return "The files together can be at most 16 MB.";
            }
            return null;
        }

        public static Offer? Make(string id, IEnumerable<Item> files)
        {
            if (!ValidId(id)) return null;
            var all = files.Take(11).ToArray();
            if (all.Length is < 4 or > 10) return null;
            for (int i = 0; i < all.Length; i++)
            {
                var f = all[i];
                if (!ValidHash(f.Hash) || f.Size < 0) return null;
                if (i < 4 && (f.Type != 15 || f.Size > NoteMax[i])) return null;
            }
            if (Limits(0, all.Skip(4).Select(f => (f.Type, (long)f.Size))) != null) return null;
            string text = "o." + id + "." + string.Concat(all.Select(f =>
                f.Type.ToString("X1") + f.Size.ToString("X6") + f.Hash));
            if (text.Length > WordMax) return null;
            string ticket = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text)))[..32];
            return new Offer(id, ticket, all, text);
        }

        public static Offer? ReadOffer(string text)
        {
            if (text.Length > WordMax || !Regex.IsMatch(text,
                @"\Ao\." + IdPattern + @"\.(?:[0-9A-F]{7}[A-Za-z0-9_-]{43}){4,10}\z")) return null;
            var files = new List<Item>();
            for (int at = 27; at < text.Length; at += 50)
            {
                int type = Convert.ToInt32(text.Substring(at, 1), 16);
                int size = Convert.ToInt32(text.Substring(at + 1, 6), 16);
                files.Add(new Item(type, size, text.Substring(at + 7, 43)));
            }
            var offer = Make(text.Substring(2, 24), files);
            return offer?.Text == text ? offer : null;
        }

        public static Query? ReadQuery(string text)
        {
            if (text.Length > 48) return null;
            var m = Regex.Match(text, @"\Aq\.(" + TicketPattern + @")\.([0-9])\." + Number + @"\z");
            return m.Success ? new Query(m.Groups[1].Value, m.Groups[2].Value[0] - '0',
                int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) : null;
        }

        public static string? ReadDone(string text) =>
            text.Length == 34 && text.StartsWith("d.", StringComparison.Ordinal) && ValidTicket(text[2..])
                ? text[2..] : null;

        public static Data? ReadData(string text)
        {
            if (text.Length > WordMax) return null;
            var m = Regex.Match(text, @"\Ap\.(" + TicketPattern + @")\.([0-9])\." + Number +
                @"\.([A-Za-z0-9+/]{2,520}={0,2})\z");
            if (!m.Success) return null;
            try
            {
                string body = m.Groups[4].Value;
                byte[] bytes = Convert.FromBase64String(body);
                if (bytes.Length == 0 || bytes.Length > Piece || Convert.ToBase64String(bytes) != body) return null;
                return new Data(m.Groups[1].Value, m.Groups[2].Value[0] - '0',
                    int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), bytes);
            }
            catch (FormatException) { return null; }
        }

        public static bool Fits(Offer offer, Data data) =>
            offer.Ticket == data.Ticket && (uint)data.File < (uint)offer.Files.Length &&
            data.Bytes.Length > 0 && offer.Files[data.File].Length(data.Part) == data.Bytes.Length;

        public static int PageSize(Item file, int page) =>
            page < 0 || page >= (file.MapSize + PageBytes - 1) / PageBytes
                ? 0 : Math.Min(PageBytes, file.MapSize - page * PageBytes);

        public static byte[]? ReadMap(string answer, Item file, int page)
        {
            int size = PageSize(file, page);
            if (size == 0 || answer.Length != 2 + size * 2 ||
                !Regex.IsMatch(answer, @"\Am\.[0-9A-F]+\z")) return null;
            byte[] map = Convert.FromHexString(answer[2..]);
            if (page * PageBytes + size == file.MapSize && file.Count % 8 != 0 &&
                (map[^1] >> (file.Count % 8)) != 0) return null;
            return map;
        }

        public static bool Has(byte[] map, int part) =>
            part >= 0 && part / 8 < map.Length && (map[part / 8] & (1 << (part % 8))) != 0;

        public static void Mark(byte[] map, int part)
        {
            if (part < 0 || part / 8 >= map.Length) throw new ArgumentOutOfRangeException(nameof(part));
            map[part / 8] |= (byte)(1 << (part % 8));
        }

        public static IEnumerable<int> Missing(Item file, int page, byte[] map)
        {
            if (map.Length == 0 || PageSize(file, page) != map.Length)
                throw new ArgumentException("Wrong bitmap size.");
            int first = page * PageBytes * 8;
            for (int i = 0; i < map.Length * 8 && first + i < file.Count; i++)
                if (!Has(map, i)) yield return first + i;
        }
    }

    public sealed partial class Engine
    {
        readonly object _bugQueue = new();
        readonly SemaphoreSlim _bugDisk = new(1, 1);
        int _bugWaiting;
        bool _sendingBugs;
        DateTime _nextBug;
        string BugsDir => Path.Combine(_dir, "bugs");
        // (asked for every packet: looking for the game each time takes longer than sending it)
        long _inGameAt = -1000;
        bool _inGame;
        bool InGame()
        {
            if (Environment.TickCount64 - _inGameAt >= 1000) (_inGame, _inGameAt) = (Playing(), Environment.TickCount64);
            return _inGame;
        }
        bool BugsWait { get { try { return WaitingBugs(BugsDir).Length > 0; } catch (Exception e) when (BugError(e)) { return false; } } }
        /// <summary>how it goes on from here, in words for the player</summary>
        public string BugGoes() => _makerAt.Length > 0 ? "Thank you! It goes to the maker of Friends when both of you are online and nobody plays." : "Thank you! It is kept, and goes to the maker of Friends once they are on your list and online. Or save a copy and send it yourself.";
        /// <summary>the newest report that waits, as a ZIP the player can send by hand</summary>
        public static bool CopyBug(string dir, string to)
        {
            try
            {
                if (WaitingBugs(Path.Combine(dir, "bugs")).LastOrDefault() is not { } folder) return false;
                if (File.Exists(to)) File.Delete(to);
                System.IO.Compression.ZipFile.CreateFromDirectory(folder, to);
                return true;
            }
            catch (Exception e) when (BugError(e)) { return false; }
        }
        public string BugsHome => _dir;
        string IncomingBugs => Path.Combine(_dir, "reports", "bugs");

        static bool BugError(Exception e) => e is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or CryptographicException
            or System.Security.SecurityException or InvalidOperationException;

        static void DropBug(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception e) when (BugError(e)) { }
        }

        static string BugHash(string path)
        {
            using var file = File.OpenRead(path);
            return BugWords.Hash(SHA256.HashData(file));
        }

        static string BugId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));

        static string[] WaitingBugs(string root) => !Directory.Exists(root) ? Array.Empty<string>() :
            Directory.GetDirectories(root).Where(p => BugWords.ValidId(Path.GetFileName(p)))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();

        // The synchronous entry point is for callers already on a worker.
        public bool KeepBug(BugDraft d, out string why)
        {
            var result = Task.Run(() => KeepBugAsync(d)).GetAwaiter().GetResult();
            why = result.Why;
            return result.Kept;
        }

        public async Task<(bool Kept, string Why)> KeepBugAsync(BugDraft d)
        {
            try
            {
                string text = d.Text, crash = d.Event;
                string[] paths = d.Files.ToArray();
                if (string.IsNullOrWhiteSpace(text) && paths.Length == 0 && crash.Length == 0)
                    return (false, "Write what happened or add a file.");
                if (text.Length > BugWords.TextMax || paths.Length > BugWords.FilesMax)
                    return (false, "Use at most 4000 characters and 6 files.");
                if (crash.Length > 4000) return (false, "The crash description is too long.");

                var names = Names();
                string game = Path.Combine(_root, "build", "play.log");
                string friends = Path.Combine(_dir, "friends.log");
                string root = BugsDir;
                string report = await MakeReport();
                return await Task.Run(() =>
                {
                    lock (_bugQueue)
                    {
                        Directory.CreateDirectory(root);
                        if (WaitingBugs(root).Length >= 5)
                            return (false, "Five reports are waiting. Try again after one has gone.");

                        var files = paths.Select(p => (Type: BugWords.TypeOf(Path.GetExtension(p)),
                            Size: new FileInfo(p).Length)).ToArray();
                        if (BugWords.Limits(text.Length, files) is { } error) return (false, error);

                        string id = BugId(), folder = Path.Combine(root, id), part = folder + ".part";
                        if (Directory.Exists(part) || Directory.Exists(folder))
                            return (false, "Please try sending again.");
                        Directory.CreateDirectory(part);
                        try
                        {
                            string words = Reports.Tidy(text);
                            if (crash.Length != 0) words = Reports.Tidy(crash) + "\n\n" + words;
                            File.WriteAllText(Path.Combine(part, "bug.txt"), words);
                            File.WriteAllText(Path.Combine(part, "report.txt"), report);
                            File.WriteAllText(Path.Combine(part, "game.txt"),
                                SessionLines(Reports.Tail(game, 2_000_000), names, 1500, true));
                            File.WriteAllText(Path.Combine(part, "friends.txt"),
                                SessionLines(Reports.Tail(friends, 100_000), names, 300, false));

                            for (int i = 0; i < files.Length; i++)
                            {
                                using var source = File.OpenRead(paths[i]);
                                if (source.Length != files[i].Size)
                                    return (false, "A file changed. Please add it again.");
                                using var dest = File.Create(Path.Combine(part, BugWords.Name(i + 4, files[i].Type)));
                                source.CopyTo(dest);
                                if (dest.Length != files[i].Size)
                                    return (false, "A file changed. Please add it again.");
                            }
                            if (DescribeBug(part, id) == null)
                                return (false, "The report or logs are too large.");
                            Directory.Move(part, folder);
                            return (true, "");
                        }
                        finally { DropBug(part); }
                    }
                });
            }
            catch (Exception e) when (BugError(e))
            {
                return (false, "Could not save the report. Check the files and free disk space.");
            }
        }

        static BugWords.Offer? DescribeBug(string folder, string id)
        {
            var items = new List<BugWords.Item>();
            var files = Directory.GetFiles(folder);
            if (files.Length is < 4 or > 10) return null;
            for (int i = 0; i < files.Length; i++)
            {
                int type = 15;
                if (i >= 4)
                {
                    string prefix = (i - 3).ToString(CultureInfo.InvariantCulture) + ".";
                    string? path = files.FirstOrDefault(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.Ordinal));
                    if (path == null || (type = BugWords.TypeOf(Path.GetExtension(path))) < 0) return null;
                }
                string file = Path.Combine(folder, BugWords.Name(i, type));
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > BugWords.FileMax ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                items.Add(new BugWords.Item(type, (int)info.Length, BugHash(file)));
            }
            return BugWords.Make(id, items);
        }

        // Called by the ordinary presence tick, also after proof of ownership.
        void SendBugs(Presence line, Friend f)
        {
            if (_sendingBugs || _disposed || _makerAt.Length == 0 || f.Code != _makerAt ||
                DateTime.UtcNow < _nextBug || InGame() || AddressOf(f.Code, _port) is not { } to ||
                !line.Online(to.Address) || line.StateOf(to.Address) != "idle") return;

            string code = f.Code;
            bool Still() => !_disposed && _makerAt == code && code.Length != 0 &&
                !InGame() && MayTell(line, f, code) &&
                line.Online(to.Address) && line.StateOf(to.Address) == "idle";

            _sendingBugs = true;
            _ = Send();

            async Task Send()
            {
                var sent = new Queue<(long When, int Size)>();
                var clock = Stopwatch.StartNew();
                int used = 0;

                // Charge the entire datagram, including both encodings and UDP/IP.
                async Task<bool> Room(int size)
                {
                    while (Still())
                    {
                        long now = clock.ElapsedMilliseconds;
                        while (sent.Count > 0 && now - sent.Peek().When >= 1000)
                            used -= sent.Dequeue().Size;
                        if (used + size <= 400 * 1024)
                        {
                            sent.Enqueue((now, size));
                            used += size;
                            return true;
                        }
                        await Task.Delay((int)Math.Max(1, 1000 - (now - sent.Peek().When)));
                    }
                    return false;
                }

                async Task<string> Tell(string word)
                {
                    if (word.Length > BugWords.WordMax ||
                        !await Room(80 + 4 * ((word.Length + 2) / 3))) return "";
                    return await line.TellAsync(to, "bug", word, Still, 1, 1500);
                }

                async Task<bool> Transfer(string folder, BugWords.Offer offer)
                {
                    string answer = await Tell(offer.Text);
                    if (answer == "done") return true;
                    if (answer != "ok") return false;

                    for (int i = 0; i < offer.Files.Length; i++)
                    {
                        var file = offer.Files[i];
                        if (file.Count == 0) continue;
                        string path = Path.Combine(folder, BugWords.Name(i, file.Type));
                        byte[] bytes = await File.ReadAllBytesAsync(path);
                        if (bytes.Length != file.Size) return false;

                        for (int page = 0; BugWords.PageSize(file, page) > 0; page++)
                        {
                            string got = await Tell($"q.{offer.Ticket}.{i}.{page}");
                            if (BugWords.ReadMap(got, file, page) is not { } map) return false;
                            foreach (var window in BugWords.Missing(file, page, map).Chunk(16))
                            {
                                if (!Still()) return false;
                                var pending = new List<Task<string>>(window.Length);
                                foreach (int n in window)
                                {
                                    string word = $"p.{offer.Ticket}.{i}.{n}." +
                                        Convert.ToBase64String(bytes, n * BugWords.Piece, file.Length(n));
                                    if (!await Room(80 + 4 * ((word.Length + 2) / 3))) break;
                                    pending.Add(line.TellAsync(to, "bug", word, Still, 1, 1500));
                                }
                                var replies = await Task.WhenAll(pending);
                                if (pending.Count != window.Length || replies.Any(r => r != "ok")) return false;
                            }
                        }
                    }
                    return await Tell("d." + offer.Ticket) == "done";
                }

                try
                {
                    string root = BugsDir;
                    foreach (string folder in await Task.Run(() => WaitingBugs(root)))
                    {
                        if (!Still()) return;
                        var offer = await Task.Run(() => DescribeBug(folder, Path.GetFileName(folder)));
                        if (offer == null) continue;
                        if (!await Transfer(folder, offer)) return;
                        await Task.Run(() => Directory.Delete(folder, true));
                        if (!_disposed) Message = "Your bug report has arrived. Thank you!";
                    }
                }
                catch (Exception e) when (BugError(e)) { }
                finally
                {
                    _nextBug = DateTime.UtcNow.AddSeconds(15);
                    _sendingBugs = false;
                }
            }
        }

        // Incoming names are derived locally. Even the ticket is checked before lookup.
        static string BugFolder(string root, string friend, string ticket)
        {
            if (!Regex.IsMatch(friend, @"\A[0-9A-F]{16}\z") || !BugWords.ValidTicket(ticket))
                throw new ArgumentException("Invalid report id.");
            string name = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(friend + "|" + ticket)))[..32];
            return Path.Combine(root, friend, name);
        }

        static string BugMap(string folder, int i) => Path.Combine(folder, "." + i + ".map");
        static string BugNote(string folder) => Path.Combine(folder, ".offer");

        static BugWords.Offer? SavedBug(string folder)
        {
            var note = new FileInfo(BugNote(folder));
            if (!note.Exists || note.Length > BugWords.WordMax) return null;
            return BugWords.ReadOffer(File.ReadAllText(note.FullName));
        }

        // Called when the maker opens the report, not merely when a toast appears.
        public static void ReadBug(string folder)
        {
            try
            {
                if (SavedBug(folder) != null && !folder.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(Path.Combine(folder, ".read"), "");
            }
            catch (Exception e) when (BugError(e)) { }
        }

        static long BugSize(string folder) => Directory.GetFiles(folder)
            .Sum(p => new FileInfo(p).Length);

        static bool BugRoom(string root, string current, long need)
        {
            if (need > BugWords.DiskMax) return false;
            if (!Directory.Exists(root)) return true;
            long used = 0;
            var read = new List<(string Folder, DateTime When, long Size)>();
            foreach (string friend in Directory.GetDirectories(root))
            {
                if ((File.GetAttributes(friend) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (string folder in Directory.GetDirectories(friend))
                {
                    if (string.Equals(folder, current, StringComparison.OrdinalIgnoreCase) ||
                        (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    long size = BugSize(folder);
                    bool partial = folder.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
                    if (partial && SavedBug(folder) is { } offer) size = Math.Max(size, offer.Space);
                    used += size;
                    if (!partial && File.Exists(Path.Combine(folder, ".read")) &&
                        Regex.IsMatch(Path.GetFileName(folder), @"\A[0-9A-F]{32}\z") &&
                        SavedBug(folder) != null)
                        read.Add((folder, File.GetLastWriteTimeUtc(BugNote(folder)), size));
                }
            }
            if (used + need <= BugWords.DiskMax) return true;
            if (used + need - read.Sum(r => r.Size) > BugWords.DiskMax) return false;
            foreach (var old in read.OrderBy(r => r.When))
            {
                Directory.Delete(old.Folder, true);
                used -= old.Size;
                if (used + need <= BugWords.DiskMax) return true;
            }
            return false;
        }

        static void StartBugFile(string folder, int i, BugWords.Item item)
        {
            string path = Path.Combine(folder, BugWords.Name(i, item.Type));
            string map = BugMap(folder, i);
            if (File.Exists(path) && new FileInfo(path).Length == item.Size &&
                File.Exists(map) && new FileInfo(map).Length == item.MapSize) return;

            // A missing data file must never inherit the old received bits.
            File.WriteAllBytes(map, new byte[item.MapSize]);
            using var file = File.Create(path);
            file.SetLength(item.Size);
        }

        static string OfferBug(string root, string friend, BugWords.Offer offer)
        {
            string folder = BugFolder(root, friend, offer.Ticket), part = folder + ".part";
            if (Directory.Exists(folder)) return SavedBug(folder)?.Text == offer.Text ? "done" : "";
            if (Directory.Exists(part) && SavedBug(part)?.Text != offer.Text)
                Directory.Delete(part, true);
            if (!BugRoom(root, part, offer.Space)) return "full";

            Directory.CreateDirectory(part);
            if (!File.Exists(BugNote(part))) File.WriteAllText(BugNote(part), offer.Text);
            for (int i = 0; i < offer.Files.Length; i++) StartBugFile(part, i, offer.Files[i]);
            return "ok";
        }

        /// <summary>the file that arrives now stays open: thousands of small parts, one after another. Only under _bugDisk</summary>
        sealed class BugInto : IDisposable
        {
            string _part = ""; int _file; FileStream? _data, _map;
            public (FileStream Data, FileStream Map) To(string part, int file, string path, string map)
            {
                if (_data == null || _map == null || _part != part || _file != file)
                {
                    Dispose();
                    try
                    {
                        _data = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 1);
                        _map = new FileStream(map, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1);
                    }
                    catch { Dispose(); throw; }
                    (_part, _file) = (part, file);
                }
                return (_data, _map);
            }
            public void Dispose() { _data?.Dispose(); _map?.Dispose(); _data = _map = null; }
        }
        readonly BugInto _bugInto = new();
        long _bugTook;
        // (nothing came for a while: whoever sent it is gone, and the files are let go)
        async void LetGo()
        {
            long at = _bugTook = Environment.TickCount64;
            await Task.Delay(5000);
            if (at != _bugTook) return;
            await _bugDisk.WaitAsync();
            try { if (at == _bugTook) _bugInto.Dispose(); } finally { _bugDisk.Release(); }
        }

        static string TakeBug(string root, string friend, string word, BugInto open, out string? arrived)
        {
            arrived = null;
            if (BugWords.ReadOffer(word) is { } description) { open.Dispose(); return OfferBug(root, friend, description); }

            var query = BugWords.ReadQuery(word);
            var data = BugWords.ReadData(word);
            if (data == null) open.Dispose();
            string? done = BugWords.ReadDone(word);
            string? ticket = query?.Ticket ?? data?.Ticket ?? done;
            if (ticket == null) return "";

            string folder = BugFolder(root, friend, ticket), part = folder + ".part";
            if (done != null && SavedBug(folder)?.Ticket == ticket) return "done";
            var offer = SavedBug(part);
            if (offer == null || offer.Ticket != ticket) return "";

            if (query != null)
            {
                if (query.File >= offer.Files.Length) return "";
                var item = offer.Files[query.File];
                int size = BugWords.PageSize(item, query.Page);
                if (size == 0) return "";
                using var map = File.OpenRead(BugMap(part, query.File));
                if (map.Length != item.MapSize) return "";
                map.Position = query.Page * BugWords.PageBytes;
                byte[] bytes = new byte[size];
                map.ReadExactly(bytes);
                return "m." + Convert.ToHexString(bytes);
            }

            if (data != null)
            {
                if (!BugWords.Fits(offer, data)) return "";
                var item = offer.Files[data.File];
                var (into, map) = open.To(part, data.File, Path.Combine(part, BugWords.Name(data.File, item.Type)), BugMap(part, data.File));
                if (map.Length != item.MapSize) return "";
                int at = data.Part / 8, bit = 1 << (data.Part % 8);
                map.Position = at;
                int old = map.ReadByte();
                if (old < 0) return "";
                if ((old & bit) != 0) return "ok";

                if (into.Length != item.Size) return "";
                into.Position = (long)data.Part * BugWords.Piece;
                into.Write(data.Bytes);
                map.Position = at;
                map.WriteByte((byte)(old | bit));
                return "ok";
            }

            for (int i = 0; i < offer.Files.Length; i++)
            {
                var item = offer.Files[i];
                byte[] map = File.ReadAllBytes(BugMap(part, i));
                if (map.Length != item.MapSize) return "";
                for (int n = 0; n < item.Count; n++)
                    if (!BugWords.Has(map, n)) return "missing";
                string path = Path.Combine(part, BugWords.Name(i, item.Type));
                if (new FileInfo(path).Length != item.Size || BugHash(path) != item.Hash)
                {
                    File.Delete(path);
                    File.Delete(BugMap(part, i));
                    return "bad";
                }
            }

            // Rename before acknowledging. A lost answer is safe to ask for again.
            Directory.Move(part, folder);
            arrived = folder;
            for (int i = 0; i < offer.Files.Length; i++)
            {
                try { File.Delete(BugMap(folder, i)); }
                catch (Exception e) when (BugError(e)) { }
            }
            return "done";
        }

        async void GotBug(Friend f, Presence.Word w)
        {
            if (_disposed || !IsMaker || _presence is not { } line ||
                w.Text.Length > BugWords.WordMax || InGame() ||
                !line.Online(w.From.Address) || line.StateOf(w.From.Address) != "idle") return;
            string code = f.Code;
            if (AddressOf(code, _port) is not { } endpoint || !endpoint.Address.Equals(w.From.Address)) return;
            if (Interlocked.Increment(ref _bugWaiting) > 64)
            {
                Interlocked.Decrement(ref _bugWaiting);
                return;
            }

            try
            {
                await _bugDisk.WaitAsync();
                try
                {
                    bool Still() => !_disposed && !InGame() && MayTell(line, f, code) &&
                        line.Online(w.From.Address) && line.StateOf(w.From.Address) == "idle";
                    if (!Still()) return;
                    if (f.Report.Length == 0)
                    {
                        if (BugWords.ReadOffer(w.Text) == null) return;
                        f.Report = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                        Save();
                    }
                    string friend = f.Report, root = IncomingBugs, from = f.Name;
                    var result = await Task.Run(() =>
                    {
                        string answer = TakeBug(root, friend, w.Text, _bugInto, out string? folder);
                        return (answer, folder);
                    });
                    if (_disposed) { _bugInto.Dispose(); return; }
                    LetGo();
                    if (result.answer.Length != 0 && Still()) line.Answer(w, result.answer);
                    if (result.folder != null) _shell.BugCame(from, result.folder);
                }
                finally { _bugDisk.Release(); }
            }
            catch (Exception e) when (BugError(e)) { }
            finally { Interlocked.Decrement(ref _bugWaiting); }
        }
    }
}
