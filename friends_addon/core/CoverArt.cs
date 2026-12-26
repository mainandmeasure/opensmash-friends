// SPDX-License-Identifier: GPL-3.0-or-later
// Automatic online cover art for games that have no custom or local picture on this PC.
// Privacy: sends only the sanitized game title to Wikipedia's public API; no cookies, accounts, paths, title IDs, or PC identifiers.
// Safety: strict HTTPS allowlist (en.wikipedia.org / upload.wikimedia.org / thumb.wikimedia.org), bounded concurrency and synchronized
// pacing/cooldown, end-to-end request+body deadline, complete PNG/JPEG structure validation, atomic local caching under covers\auto\,
// in-memory negative/error backoff so offline launches never stall or retry-spam, and race-free Lazy in-flight deduplication.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class CoverArt
    {
        public const int MaxImageBytes = 4 << 20;   // 4 MiB cap
        public const int MaxApiBytes = 256 << 10;   // 256 KiB cap
        public const int MinDimension = 32, MaxDimension = 4096;
        const int MaxCachedFiles = 200;
        const int MaxHops = 3;
        const string UserAgent = "OpenSmashFriends/3.10 (+https://github.com/mainandmeasure/opensmash-friends)";
        static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
        static readonly TimeSpan MissTtl = TimeSpan.FromDays(7);
        static readonly TimeSpan ErrorTtl = TimeSpan.FromMinutes(30);
        static readonly TimeSpan MinRequestGap = TimeSpan.FromMilliseconds(350);

        static readonly SemaphoreSlim Concurrency = new(2, 2);
        static readonly SemaphoreSlim PaceLock = new(1, 1);
        static readonly object RateLock = new();
        static DateTime _nextPaceUtc = DateTime.MinValue;
        static DateTime _rateLimitUntilUtc = DateTime.MinValue;

        static readonly ConcurrentDictionary<string, Lazy<Task<string>>> InFlight = new(StringComparer.OrdinalIgnoreCase);
        static readonly object CacheFileLock = new();
        static readonly Dictionary<string, Dictionary<string, NegativeEntry>> NegativeMemory = new(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<(string Path, long Length, long WriteTicks)> InvalidatedFiles = new();

        static readonly HttpClient SharedHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>test hooks (null / defaults in production)</summary>
        public sealed record FetchReply(HttpStatusCode Status, byte[] Body, Uri? Location = null, TimeSpan? RetryAfter = null);
        public static Func<Uri, CancellationToken, Task<FetchReply>>? TransportForTest;
        public static TimeSpan RequestTimeout = DefaultTimeout;
        public static bool SkipPacingForTest;
        public static bool Disabled => string.Equals(Environment.GetEnvironmentVariable("OSF_AUTO_COVERS"), "off", StringComparison.OrdinalIgnoreCase);

        static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
        {
            "en.wikipedia.org",
            "upload.wikimedia.org",
            "thumb.wikimedia.org",
        };
        static readonly Regex CacheFileName = new(@"^[0-9a-f]{24}\.(png|jpg)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly HashSet<string> StopWords = new(StringComparer.Ordinal) { "the", "of", "and", "a", "an", "in", "on", "to", "for", "game", "edition", "deluxe", "hd", "remastered" };

        /// <summary>Sanitizes a game title before sending it over the network: no paths, title IDs, brackets, extensions, or control chars.</summary>
        public static string SanitizeTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            // Strip trailing slashes/backslashes first so "C:\Users\me\Game\" does not leak the whole path
            s = s.TrimEnd('\\', '/');
            int sep = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
            if (sep >= 0) s = s[(sep + 1)..];
            // Reject residual drive prefixes or path-like tokens
            if (Regex.IsMatch(s, @"^[A-Za-z]:") || s.Contains('\\') || s.Contains('/')) return "";
            s = Regex.Replace(s, @"\.(exe|lnk|xci|nsp|iso|rom|bin)\z", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\[[^\]]*\]|\([^)]*\)", " ");
            // Normalize control chars and underscores BEFORE token removal so underscore-delimited IDs/versions are caught cleanly
            s = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Replace('_', ' ');
            // Strip unbracketed Switch/Switch 2 title IDs (16-hex 0100.../0400...), standalone 8-16 hex IDs, and version tokens
            s = Regex.Replace(s, @"(?<![0-9A-Fa-f])0[14]00[0-9A-Fa-f]{12}(?![0-9A-Fa-f])", " ");
            s = Regex.Replace(s, @"\b[0-9A-Fa-f]{8,16}\b", " ");
            s = Regex.Replace(s, @"\bv\d+(\.\d+){0,3}\b", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '.', ':');
            if (s.Length > 100) s = s[..100].Trim();
            // Reject empty, too short, or identifier-only titles with no letters
            if (s.Length < 2 || !Regex.IsMatch(s, @"\p{L}")) return "";
            return s;
        }

        public static string TitleKey(string title)
        {
            string clean = SanitizeTitle(title);
            if (clean.Length == 0) return "";
            string norm = Regex.Replace(clean.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");
            if (norm.Length == 0) return "";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)).AsSpan(0, 12)).ToLowerInvariant();
        }

        public static string AutoDir(string friendsFolder) => Path.Combine(friendsFolder, "covers", "auto");

        public static bool IsAutoCoverPath(string friendsFolder, string path)
        {
            if (string.IsNullOrWhiteSpace(friendsFolder) || string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string dir = Path.GetFullPath(AutoDir(friendsFolder)).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(path);
                return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }

        /// <summary>Returns an existing cached auto-cover path for this game title, or "" if not cached locally or invalidated.</summary>
        public static string CachedPath(string friendsFolder, string gameName)
        {
            if (string.IsNullOrWhiteSpace(friendsFolder)) return "";
            string key = TitleKey(gameName);
            if (key.Length == 0) return "";
            string dir = AutoDir(friendsFolder);
            foreach (string ext in new[] { ".png", ".jpg" })
            {
                string p = Path.Combine(dir, key + ext);
                try
                {
                    var fi = new FileInfo(p);
                    if (!fi.Exists || fi.Length < 64) continue;
                    string full = fi.FullName.ToLowerInvariant();
                    lock (CacheFileLock)
                        if (InvalidatedFiles.Contains((full, fi.Length, fi.LastWriteTimeUtc.Ticks))) continue;
                    return p;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return "";
        }

        /// <summary>Invalidates a corrupt or undecodable auto-cached cover (even if deletion fails due to file lock) and records bounded backoff.</summary>
        public static void InvalidateCached(string friendsFolder, string gameName, string badPath, bool backoff = true)
        {
            if (IsAutoCoverPath(friendsFolder, badPath))
            {
                try
                {
                    var fi = new FileInfo(badPath);
                    if (fi.Exists)
                    {
                        var stamp = (fi.FullName.ToLowerInvariant(), fi.Length, fi.LastWriteTimeUtc.Ticks);
                        lock (CacheFileLock) InvalidatedFiles.Add(stamp);
                        File.Delete(badPath);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (backoff && !string.IsNullOrWhiteSpace(friendsFolder))
            {
                string key = TitleKey(gameName);
                if (key.Length > 0) WriteNegative(AutoDir(friendsFolder), key, "error");
            }
        }

        public static bool IsAllowedUri(Uri uri) =>
            uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && AllowedHosts.Contains(uri.Host);

        sealed class NegativeEntry
        {
            public string Kind { get; set; } = "";   // "miss" or "error"
            public DateTime AtUtc { get; set; }
        }

        static Dictionary<string, NegativeEntry> GetNegativeMapLocked(string dir)
        {
            string fullDir;
            try { fullDir = Path.GetFullPath(dir); } catch (Exception) { fullDir = dir; }
            if (NegativeMemory.TryGetValue(fullDir, out var cached)) return cached;
            var map = new Dictionary<string, NegativeEntry>(StringComparer.OrdinalIgnoreCase);
            string file = Path.Combine(dir, "cache.json");
            try
            {
                if (File.Exists(file))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, NegativeEntry>>(File.ReadAllText(file));
                    if (loaded != null) foreach (var kv in loaded) map[kv.Key] = kv.Value;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            NegativeMemory[fullDir] = map;
            return map;
        }

        static void WriteNegative(string dir, string key, string kind)
        {
            string file = Path.Combine(dir, "cache.json");
            lock (CacheFileLock)
            {
                var map = GetNegativeMapLocked(dir);
                map[key] = new NegativeEntry { Kind = kind, AtUtc = DateTime.UtcNow };
                if (map.Count > 500)
                    foreach (var old in map.OrderBy(kv => kv.Value.AtUtc).Take(map.Count - 400).Select(kv => kv.Key).ToList()) map.Remove(old);
                try
                {
                    Directory.CreateDirectory(dir);
                    string part = file + "." + Guid.NewGuid().ToString("N")[..6] + ".new";
                    File.WriteAllText(part, JsonSerializer.Serialize(map));
                    File.Move(part, file, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        /// <summary>Returns the UTC deadline until which lookups for this title should be suppressed (negative cache or global rate-limit), or DateTime.MinValue if ready now.</summary>
        public static DateTime RetryAfterUtc(string friendsFolder, string gameName)
        {
            DateTime until = DateTime.MinValue;
            lock (RateLock) { if (_rateLimitUntilUtc > until) until = _rateLimitUntilUtc; }
            if (string.IsNullOrWhiteSpace(friendsFolder)) return until;
            string key = TitleKey(gameName);
            if (key.Length == 0) return DateTime.MaxValue;
            string dir = AutoDir(friendsFolder);
            lock (CacheFileLock)
            {
                var map = GetNegativeMapLocked(dir);
                if (map.TryGetValue(key, out var e))
                {
                    DateTime exp = e.AtUtc + (e.Kind == "miss" ? MissTtl : ErrorTtl);
                    if (exp > until) until = exp;
                }
            }
            return until;
        }

        static bool IsBackedOff(string dir, string key)
        {
            lock (CacheFileLock)
            {
                var map = GetNegativeMapLocked(dir);
                if (!map.TryGetValue(key, out var e)) return false;
                var age = DateTime.UtcNow - e.AtUtc;
                return e.Kind == "miss" ? age < MissTtl : age < ErrorTtl;
            }
        }

        public static void ClearCooldownForTest()
        {
            lock (RateLock) { _nextPaceUtc = DateTime.MinValue; _rateLimitUntilUtc = DateTime.MinValue; }
            lock (CacheFileLock) { NegativeMemory.Clear(); InvalidatedFiles.Clear(); }
            InFlight.Clear();
            RequestTimeout = DefaultTimeout;
        }

        /// <summary>Asynchronously fetches and locally caches a validated PNG/JPEG cover for the given game title, or returns "" on miss/offline/cancel.</summary>
        public static Task<string> EnsureAsync(string friendsFolder, string gameName, CancellationToken ct = default)
        {
            if (Disabled || ct.IsCancellationRequested || string.IsNullOrWhiteSpace(friendsFolder)) return Task.FromResult("");
            string title = SanitizeTitle(gameName);
            string key = TitleKey(title);
            if (title.Length == 0 || key.Length == 0) return Task.FromResult("");
            string cached = CachedPath(friendsFolder, title);
            if (cached.Length > 0) return Task.FromResult(cached);
            string dir = AutoDir(friendsFolder);
            if (IsBackedOff(dir, key)) return Task.FromResult("");
            string flightKey = friendsFolder + "|" + key;

            // Race-free Lazy registration: factory never executes until entry.Value is read AFTER GetOrAdd succeeds,
            // and finally removes ONLY the exact registered Lazy instance.
            Lazy<Task<string>>? holder = null;
            holder = new Lazy<Task<string>>(
                () => FetchAndCacheAsync(friendsFolder, dir, title, key, flightKey, holder!, ct),
                LazyThreadSafetyMode.ExecutionAndPublication);
            var registered = InFlight.GetOrAdd(flightKey, holder);
            return registered.Value;
        }

        enum FetchOutcome { Ok, Miss, Error, Throttled, Cancelled }

        static async Task<string> FetchAndCacheAsync(string friendsFolder, string dir, string title, string key, string flightKey, Lazy<Task<string>> self, CancellationToken ct)
        {
            try
            {
                await Concurrency.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested) return "";
                    string cached = CachedPath(friendsFolder, title);
                    if (cached.Length > 0) return cached;
                    if (IsBackedOff(dir, key)) return "";

                    var (candidates, outcome) = await LookupCandidatesAsync(title, ct).ConfigureAwait(false);
                    if (outcome is FetchOutcome.Cancelled or FetchOutcome.Throttled) return "";
                    if (outcome == FetchOutcome.Error) { WriteNegative(dir, key, "error"); return ""; }
                    if (candidates.Count == 0) { WriteNegative(dir, key, "miss"); return ""; }

                    bool hadError = false, hadThrottle = false;
                    foreach (var uri in candidates)
                    {
                        if (ct.IsCancellationRequested) return "";
                        var (data, dlOutcome) = await DownloadBytesAsync(uri, MaxImageBytes, ct).ConfigureAwait(false);
                        if (dlOutcome == FetchOutcome.Cancelled) return "";
                        if (dlOutcome == FetchOutcome.Throttled) { hadThrottle = true; break; }
                        if (dlOutcome == FetchOutcome.Error) { hadError = true; continue; }
                        if (data == null || !ValidateImage(data, out string ext)) continue;

                        Directory.CreateDirectory(dir);
                        string target = Path.Combine(dir, key + ext);
                        string part = target + "." + Guid.NewGuid().ToString("N")[..6] + ".new";
                        try
                        {
                            File.WriteAllBytes(part, data);
                            File.Move(part, target, true);
                        }
                        finally { try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } }
                        PruneCache(dir);
                        return target;
                    }
                    if (!hadThrottle && !ct.IsCancellationRequested) WriteNegative(dir, key, hadError ? "error" : "miss");
                    return "";
                }
                finally { Concurrency.Release(); }
            }
            catch (OperationCanceledException) { return ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or JsonException)
            {
                if (!ct.IsCancellationRequested) WriteNegative(dir, key, "error");
                return "";
            }
            finally { InFlight.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(flightKey, self)); }
        }

        static async Task<(List<Uri> Candidates, FetchOutcome Outcome)> LookupCandidatesAsync(string title, CancellationToken ct)
        {
            var result = new List<Uri>();
            string query = Uri.EscapeDataString(title);
            var apiUri = new Uri($"https://en.wikipedia.org/w/api.php?action=query&format=json&generator=search&gsrsearch={query}&gsrlimit=5&prop=pageimages|description&piprop=thumbnail|original&pilicense=any&pithumbsize=500");
            var (body, outcome) = await DownloadBytesAsync(apiUri, MaxApiBytes, ct).ConfigureAwait(false);
            if (outcome != FetchOutcome.Ok || body == null) return (result, outcome == FetchOutcome.Ok ? FetchOutcome.Miss : outcome);
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Object)
                    return (result, FetchOutcome.Miss);

                var scored = new List<(int Score, int Index, string Thumb, string Orig)>();
                foreach (var prop in pages.EnumerateObject())
                {
                    var p = prop.Value;
                    string pageTitle = p.TryGetProperty("title", out var pt) ? pt.GetString() ?? "" : "";
                    string desc = p.TryGetProperty("description", out var pd) ? pd.GetString() ?? "" : "";
                    int index = p.TryGetProperty("index", out var pi) && pi.TryGetInt32(out int idx) ? idx : 99;
                    string thumb = p.TryGetProperty("thumbnail", out var th) && th.TryGetProperty("source", out var ts) ? ts.GetString() ?? "" : "";
                    string orig = p.TryGetProperty("original", out var og) && og.TryGetProperty("source", out var os) ? os.GetString() ?? "" : "";
                    if (thumb.Length == 0 && orig.Length == 0) continue;
                    int score = ScoreCandidate(title, pageTitle, desc, index);
                    if (score >= 30) scored.Add((score, index, thumb, orig));
                }

                foreach (var item in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Index).Take(2))
                    foreach (var u in BuildImageUrls(item.Thumb, item.Orig))
                        if (!result.Contains(u)) result.Add(u);
                return (result, result.Count > 0 ? FetchOutcome.Ok : FetchOutcome.Miss);
            }
            catch (JsonException) { return (result, FetchOutcome.Miss); }
        }

        static int ParseRoman(string tok)
        {
            // Support Roman sequel numerals II..XXXIX plus standalone V (5) and X (10), skipping standalone "i"
            if (tok.Length == 0 || tok.Length > 7 || tok == "i") return 0;
            int total = 0, prev = 0;
            for (int i = tok.Length - 1; i >= 0; i--)
            {
                int val = tok[i] switch { 'i' => 1, 'v' => 5, 'x' => 10, _ => 0 };
                if (val == 0) return 0;
                total += val < prev ? -val : val;
                prev = val;
            }
            if (total is < 2 or > 39) return 0;
            // Verify canonical Roman form so arbitrary strings like "xixx" are not misread as numbers
            string[] tens = { "", "x", "xx", "xxx" }, ones = { "", "i", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix" };
            return (tens[total / 10] + ones[total % 10]) == tok ? total : 0;
        }

        static List<int> ExtractNumbers(string norm)
        {
            var nums = new List<int>();
            foreach (var tok in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(tok, out int n) && n is >= 1 and <= 99) nums.Add(n);
                else if (ParseRoman(tok) is > 0 and int rn) nums.Add(rn);
            }
            return nums;
        }

        public static int ScoreCandidate(string query, string pageTitle, string description, int searchIndex)
        {
            string qNorm = NormalizeForMatch(query);
            string pNorm = NormalizeForMatch(pageTitle);
            if (qNorm.Length == 0 || pNorm.Length == 0) return 0;

            // Enforce symmetric sequel/edition number compatibility (e.g., rejects Mario Kart 8 vs 7, FF XIII vs XIV, Super Mario Galaxy vs Galaxy 2, Mario Kart vs Mario Kart 8)
            var qNums = ExtractNumbers(qNorm);
            var pNums = ExtractNumbers(pNorm);
            if (!qNums.SequenceEqual(pNums)) return 0;

            var qWords = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var pWords = pNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var pSet = pWords.ToHashSet(StringComparer.Ordinal);
            var qDistinct = qWords.Where(w => !StopWords.Contains(w)).ToArray();
            if (qDistinct.Length == 0) qDistinct = qWords;
            var pDistinct = pWords.Where(w => !StopWords.Contains(w)).ToArray();
            if (pDistinct.Length == 0) pDistinct = pWords;
            int hitAll = qWords.Count(w => pSet.Contains(w));
            int hitDistinct = qDistinct.Count(w => pSet.Contains(w));

            int titleScore;
            if (pNorm == qNorm) titleScore = 60;
            else if (pNorm.StartsWith(qNorm + " ", StringComparison.Ordinal))
            {
                // Require substantial distinctive-word coverage (e.g. "Mario Kart 8" -> "Mario Kart 8 Deluxe" OK, "Mario" -> "Mario Tennis Fever" rejected)
                if (hitDistinct == 0 || (qDistinct.Length < 2 && qNorm.Length < 8)) return 0;
                double precision = (double)hitDistinct / pDistinct.Length;
                if (precision < 0.5) return 0;
                titleScore = 45;
            }
            else if (qNorm.StartsWith(pNorm + " ", StringComparison.Ordinal))
            {
                double recall = (double)hitDistinct / qDistinct.Length;
                if (hitDistinct == 0 || recall < 0.67) return 0;
                titleScore = 40;
            }
            else
            {
                if (hitDistinct == 0) return 0;   // zero distinctive title overlap: never match by description alone
                double recall = (double)hitDistinct / qDistinct.Length;
                double precision = (double)hitDistinct / pDistinct.Length;
                if (recall < 0.5 || precision < 0.5) return 0;
                titleScore = (int)(45.0 * hitAll / qWords.Length);
            }
            if (titleScore < 25) return 0;

            int score = titleScore;
            string d = description.ToLowerInvariant();
            if (d.Contains("disambiguation") || d.Contains("theme park") || d.Contains("attraction") || d.Contains("voice actor") || d.Contains("fictional character") || d.Contains("soundtrack") || d.Contains("film"))
                return 0;
            if (d.Contains("video game") && !d.Contains("series"))
                score += 35;
            else if (d.Contains("fighting game") || d.Contains("racing game") || d.Contains("sports game") || d.Contains("platform game") || d.Contains("role-playing game") || d.Contains("action-adventure game"))
                score += 35;
            else if (d.Contains("video game series"))
                score -= 15;
            else if (d.Contains("game"))
                score += 15;

            score += Math.Max(0, 10 - searchIndex * 2);
            return score;
        }

        static string NormalizeForMatch(string text)
        {
            string s = text.ToLowerInvariant();
            s = Regex.Replace(s, @"\bgta\b", "grand theft auto");
            s = Regex.Replace(s, @"\bsmash\b", "super smash bros");
            s = Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim();
            return s;
        }

        /// <summary>Produces clean allowlisted HTTPS image URLs, converting Wikimedia .webp URLs to portable PNG thumbnails.</summary>
        public static List<Uri> BuildImageUrls(string thumbUrl, string originalUrl)
        {
            var urls = new List<Uri>();
            void Add(string raw)
            {
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var u)) return;
                var clean = new UriBuilder(u) { Query = "" }.Uri;
                if (!IsAllowedUri(clean)) return;

                string path = clean.AbsolutePath;
                string lower = path.ToLowerInvariant();
                if (lower.EndsWith(".svg")) return;

                if (lower.EndsWith(".webp"))
                {
                    if (clean.Host.Equals("thumb.wikimedia.org", StringComparison.OrdinalIgnoreCase) && path.Contains("/thumb/", StringComparison.OrdinalIgnoreCase))
                    {
                        var pngThumb = new Uri(clean.AbsoluteUri + ".png");
                        if (IsAllowedUri(pngThumb) && !urls.Contains(pngThumb)) urls.Add(pngThumb);
                        return;
                    }
                    var m = Regex.Match(path, @"^/wikipedia/([^/]+)/([0-9a-f]/[0-9a-f]{2})/([^/]+\.webp)$", RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        string lang = m.Groups[1].Value, hash = m.Groups[2].Value, file = m.Groups[3].Value;
                        foreach (int width in new[] { 330, 250 })
                        {
                            var pngThumb = new Uri($"https://thumb.wikimedia.org/wikipedia/{lang}/thumb/{hash}/{file}/{width}px-{file}.png");
                            if (IsAllowedUri(pngThumb) && !urls.Contains(pngThumb)) urls.Add(pngThumb);
                        }
                    }
                    return;
                }

                if (lower.EndsWith(".png") || lower.EndsWith(".jpg") || lower.EndsWith(".jpeg"))
                {
                    if (!urls.Contains(clean)) urls.Add(clean);
                }
            }

            if (thumbUrl.Length > 0) Add(thumbUrl);
            if (originalUrl.Length > 0) Add(originalUrl);
            return urls;
        }

        static async Task<(byte[]? Body, FetchOutcome Outcome)> DownloadBytesAsync(Uri start, int maxBytes, CancellationToken ct)
        {
            Uri current = start;
            for (int hop = 0; hop <= MaxHops; hop++)
            {
                if (ct.IsCancellationRequested) return (null, FetchOutcome.Cancelled);
                if (!IsAllowedUri(current)) return (null, FetchOutcome.Miss);
                var pace = await PaceAsync(ct).ConfigureAwait(false);
                if (pace != FetchOutcome.Ok) return (null, pace);

                // End-to-end deadline covering headers, stream acquisition, and full response body read.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(RequestTimeout);
                FetchReply reply;
                try
                {
                    if (TransportForTest != null) reply = await TransportForTest(current, deadline.Token).ConfigureAwait(false);
                    else reply = await LiveGetAsync(current, maxBytes, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (null, FetchOutcome.Cancelled); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return (null, FetchOutcome.Error); }

                int code = (int)reply.Status;
                if (code is >= 301 and <= 308 && reply.Location != null)
                {
                    current = reply.Location.IsAbsoluteUri ? reply.Location : new Uri(current, reply.Location);
                    continue;
                }
                if (reply.Status == HttpStatusCode.TooManyRequests || code is 502 or 503 or 504)
                {
                    var wait = reply.RetryAfter ?? TimeSpan.FromSeconds(30);
                    if (wait < TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
                    if (wait > TimeSpan.FromSeconds(120)) wait = TimeSpan.FromSeconds(120);
                    SetRateLimit(wait);
                    return (null, FetchOutcome.Throttled);
                }
                if (code < 200 || code >= 300) return (null, FetchOutcome.Miss);
                if (reply.Body.Length == 0 || reply.Body.Length > maxBytes) return (null, FetchOutcome.Miss);
                return (reply.Body, FetchOutcome.Ok);
            }
            return (null, FetchOutcome.Miss);
        }

        /// <summary>Internal direct HTTP fetch helper with end-to-end body deadline (also exercised by loopback stalled-body tests).</summary>
        public static async Task<FetchReply> LiveGetWithDeadlineAsync(Uri uri, int maxBytes, TimeSpan timeout, CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            return await LiveGetAsync(uri, maxBytes, deadline.Token).ConfigureAwait(false);
        }

        static async Task<FetchReply> LiveGetAsync(Uri uri, int maxBytes, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            TimeSpan? retryAfter = null;
            if (resp.Headers.RetryAfter?.Delta is { } delta) retryAfter = delta;
            else if (resp.Headers.RetryAfter?.Date is { } date) retryAfter = date - DateTimeOffset.UtcNow;

            int code = (int)resp.StatusCode;
            if (code is >= 301 and <= 308) return new FetchReply(resp.StatusCode, Array.Empty<byte>(), resp.Headers.Location, retryAfter);
            if (!resp.IsSuccessStatusCode) return new FetchReply(resp.StatusCode, Array.Empty<byte>(), null, retryAfter);
            if (resp.Content.Headers.ContentLength is long cl && cl > maxBytes) return new FetchReply(HttpStatusCode.RequestEntityTooLarge, Array.Empty<byte>());

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            int total = 0, read;
            while ((read = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes) return new FetchReply(HttpStatusCode.RequestEntityTooLarge, Array.Empty<byte>());
                ms.Write(buf, 0, read);
            }
            return new FetchReply(resp.StatusCode, ms.ToArray(), null, retryAfter);
        }

        static void SetRateLimit(TimeSpan wait)
        {
            var until = DateTime.UtcNow + wait;
            lock (RateLock)
            {
                if (until > _rateLimitUntilUtc) _rateLimitUntilUtc = until;
            }
        }

        static async Task<FetchOutcome> PaceAsync(CancellationToken ct)
        {
            // Always honor active global rate limits even when spacing is skipped in tests.
            await PaceLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    if (ct.IsCancellationRequested) return FetchOutcome.Cancelled;
                    DateTime now = DateTime.UtcNow, paceUntil, limitUntil;
                    lock (RateLock) { paceUntil = _nextPaceUtc; limitUntil = _rateLimitUntilUtc; }
                    if (limitUntil > now)
                    {
                        var limitWait = limitUntil - now;
                        if (limitWait > TimeSpan.FromSeconds(5)) return FetchOutcome.Throttled;
                        await Task.Delay(limitWait, ct).ConfigureAwait(false);
                        continue;   // re-check inside loop after waking
                    }
                    if (!SkipPacingForTest && paceUntil > now)
                    {
                        await Task.Delay(paceUntil - now, ct).ConfigureAwait(false);
                        continue;   // re-check in case another worker recorded a 429 while we waited
                    }
                    if (!SkipPacingForTest)
                    {
                        lock (RateLock)
                        {
                            if (_rateLimitUntilUtc > DateTime.UtcNow) continue;
                            _nextPaceUtc = DateTime.UtcNow + MinRequestGap;
                        }
                    }
                    return FetchOutcome.Ok;
                }
            }
            catch (OperationCanceledException) { return FetchOutcome.Cancelled; }
            finally { PaceLock.Release(); }
        }

        /// <summary>Validates complete PNG (IHDR + IDAT + IEND chunks) or JPEG (SOI + SOF + SOS + EOI) structure and dimensions ([32..4096] px).</summary>
        public static bool ValidateImage(byte[] data, out string ext)
        {
            ext = "";
            if (data == null || data.Length < 64 || data.Length > MaxImageBytes) return false;

            // PNG: 8-byte signature + valid chunk chain starting with IHDR, containing IDAT, ending with IEND
            if (data.Length >= 45 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
                && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            {
                int off = 8;
                bool sawIhdr = false, sawIdat = false, sawIend = false;
                while (off + 12 <= data.Length)
                {
                    uint len = ReadBeU32(data, off);
                    if (len > (uint)(data.Length - off - 12)) return false;   // truncated chunk
                    uint type = ReadBeU32(data, off + 4);
                    int payload = off + 8;
                    if (!sawIhdr)
                    {
                        if (type != 0x49484452u || len != 13) return false;   // IHDR must be first & 13 bytes
                        int w = (int)ReadBeU32(data, payload), h = (int)ReadBeU32(data, payload + 4);
                        if (w is < MinDimension or > MaxDimension || h is < MinDimension or > MaxDimension) return false;
                        sawIhdr = true;
                    }
                    else if (type == 0x49444154u && len > 0) sawIdat = true;   // IDAT
                    else if (type == 0x49454E44u) { sawIend = len == 0; break; }   // IEND
                    off = payload + (int)len + 4;   // skip data + CRC
                }
                if (sawIhdr && sawIdat && sawIend) { ext = ".png"; return true; }
                return false;
            }

            // JPEG: SOI (FF D8), valid SOF dimensions, SOS (FF DA), and trailing EOI (FF D9)
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            {
                // Verify trailing EOI marker near end (ignoring optional zero padding)
                int end = data.Length - 1;
                while (end > 2 && data[end] == 0) end--;
                if (end < 3 || data[end - 1] != 0xFF || data[end] != 0xD9) return false;

                int i = 2;
                bool sawSof = false, sawSos = false;
                while (i + 2 < end)
                {
                    if (data[i] != 0xFF) return false;
                    while (i < end && data[i] == 0xFF) i++;
                    if (i >= end) return false;
                    byte marker = data[i++];
                    if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
                    if (marker == 0xD9) break;
                    if (i + 2 > data.Length) return false;
                    int segLen = (data[i] << 8) | data[i + 1];
                    if (segLen < 2 || i + segLen > data.Length) return false;
                    if (marker == 0xDA) { sawSos = true; break; }   // SOS starts entropy scan up to EOI
                    bool isSof = marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
                    if (isSof && segLen >= 7)
                    {
                        int h = (data[i + 3] << 8) | data[i + 4];
                        int w = (data[i + 5] << 8) | data[i + 6];
                        if (w is < MinDimension or > MaxDimension || h is < MinDimension or > MaxDimension) return false;
                        sawSof = true;
                    }
                    i += segLen;
                }
                if (sawSof && sawSos) { ext = ".jpg"; return true; }
            }
            return false;
        }

        static uint ReadBeU32(byte[] d, int off) => ((uint)d[off] << 24) | ((uint)d[off + 1] << 16) | ((uint)d[off + 2] << 8) | d[off + 3];

        static void PruneCache(string dir)
        {
            try
            {
                var files = Directory.EnumerateFiles(dir)
                    .Where(f => CacheFileName.IsMatch(Path.GetFileName(f)))
                    .Select(f => new FileInfo(f))
                    .ToList();
                if (files.Count <= MaxCachedFiles) return;
                foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Count - MaxCachedFiles))
                    try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
