// SPDX-License-Identifier: GPL-3.0-or-later
// Automatic online cover art for games that have no custom or local picture on this PC.
// Privacy: sends only the sanitized game title to Wikipedia's public API; no cookies, accounts, paths, or PC identifiers.
// Safety: strict HTTPS allowlist (en.wikipedia.org / upload.wikimedia.org / thumb.wikimedia.org), bounded concurrency and pacing,
// binary PNG/JPEG header and dimension validation, atomic local caching under covers\auto\, and negative/error backoff so offline
// launches never stall or retry-spam.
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
        static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        static readonly TimeSpan MissTtl = TimeSpan.FromDays(7);
        static readonly TimeSpan ErrorTtl = TimeSpan.FromMinutes(30);
        static readonly TimeSpan MinRequestGap = TimeSpan.FromMilliseconds(350);

        static readonly SemaphoreSlim Concurrency = new(2, 2);
        static readonly SemaphoreSlim PaceLock = new(1, 1);
        static readonly ConcurrentDictionary<string, Task<string>> InFlight = new(StringComparer.OrdinalIgnoreCase);
        static readonly object CacheFileLock = new();
        static DateTime _nextAllowedUtc = DateTime.MinValue;

        static readonly HttpClient SharedHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = RequestTimeout };

        /// <summary>test hook: replaces the live HTTP transport (null = real HTTPS client)</summary>
        public sealed record FetchReply(HttpStatusCode Status, byte[] Body, Uri? Location = null, TimeSpan? RetryAfter = null);
        public static Func<Uri, CancellationToken, Task<FetchReply>>? TransportForTest;
        public static bool SkipPacingForTest;
        public static bool Disabled => string.Equals(Environment.GetEnvironmentVariable("OSF_AUTO_COVERS"), "off", StringComparison.OrdinalIgnoreCase);

        static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
        {
            "en.wikipedia.org",
            "upload.wikimedia.org",
            "thumb.wikimedia.org",
        };

        /// <summary>Sanitizes a game title before sending it over the network: no paths, brackets, extensions, or control chars.</summary>
        public static string SanitizeTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw;
            int sep = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
            if (sep >= 0 && sep + 1 < s.Length) s = s[(sep + 1)..];
            s = Regex.Replace(s, @"\.(exe|lnk|xci|nsp|iso|rom|bin)\z", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\[[^\]]*\]|\([^)]*\)", " ");
            s = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            s = Regex.Replace(s.Replace('_', ' '), @"\s+", " ").Trim(' ', '-', '.', ':');
            if (s.Length > 100) s = s[..100].Trim();
            return s.Length >= 2 ? s : "";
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

        /// <summary>Returns an existing cached auto-cover path for this game title, or "" if not cached locally.</summary>
        public static string CachedPath(string friendsFolder, string gameName)
        {
            if (string.IsNullOrWhiteSpace(friendsFolder)) return "";
            string key = TitleKey(gameName);
            if (key.Length == 0) return "";
            string dir = AutoDir(friendsFolder);
            foreach (string ext in new[] { ".png", ".jpg" })
            {
                string p = Path.Combine(dir, key + ext);
                try { if (File.Exists(p) && new FileInfo(p).Length >= 128) return p; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return "";
        }

        public static bool IsAllowedUri(Uri uri) =>
            uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && AllowedHosts.Contains(uri.Host);

        sealed class NegativeEntry
        {
            public string Kind { get; set; } = "";   // "miss" or "error"
            public DateTime AtUtc { get; set; }
        }

        static Dictionary<string, NegativeEntry> ReadNegativeCache(string dir)
        {
            string file = Path.Combine(dir, "cache.json");
            lock (CacheFileLock)
            {
                try
                {
                    if (!File.Exists(file)) return new(StringComparer.OrdinalIgnoreCase);
                    return JsonSerializer.Deserialize<Dictionary<string, NegativeEntry>>(File.ReadAllText(file)) ?? new(StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
            }
        }

        static void WriteNegative(string dir, string key, string kind)
        {
            string file = Path.Combine(dir, "cache.json");
            lock (CacheFileLock)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    var map = File.Exists(file)
                        ? JsonSerializer.Deserialize<Dictionary<string, NegativeEntry>>(File.ReadAllText(file)) ?? new(StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, NegativeEntry>(StringComparer.OrdinalIgnoreCase);
                    map[key] = new NegativeEntry { Kind = kind, AtUtc = DateTime.UtcNow };
                    // Keep cache small
                    if (map.Count > 500)
                        foreach (var old in map.OrderBy(kv => kv.Value.AtUtc).Take(map.Count - 400).Select(kv => kv.Key).ToList()) map.Remove(old);
                    File.WriteAllText(file + ".new", JsonSerializer.Serialize(map));
                    File.Move(file + ".new", file, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }

        static bool IsBackedOff(string dir, string key)
        {
            var map = ReadNegativeCache(dir);
            if (!map.TryGetValue(key, out var e)) return false;
            var age = DateTime.UtcNow - e.AtUtc;
            return e.Kind == "miss" ? age < MissTtl : age < ErrorTtl;
        }

        public static void ClearCooldownForTest()
        {
            _nextAllowedUtc = DateTime.MinValue;
            InFlight.Clear();
        }

        /// <summary>Asynchronously fetches and locally caches a validated PNG/JPEG cover for the given game title, or returns "" on miss/offline.</summary>
        public static Task<string> EnsureAsync(string friendsFolder, string gameName, CancellationToken ct = default)
        {
            if (Disabled || string.IsNullOrWhiteSpace(friendsFolder)) return Task.FromResult("");
            string title = SanitizeTitle(gameName);
            string key = TitleKey(title);
            if (title.Length == 0 || key.Length == 0) return Task.FromResult("");
            string cached = CachedPath(friendsFolder, title);
            if (cached.Length > 0) return Task.FromResult(cached);
            string dir = AutoDir(friendsFolder);
            if (IsBackedOff(dir, key)) return Task.FromResult("");
            string flightKey = friendsFolder + "|" + key;
            return InFlight.GetOrAdd(flightKey, _ => FetchAndCacheAsync(friendsFolder, dir, title, key, flightKey, ct));
        }

        static async Task<string> FetchAndCacheAsync(string friendsFolder, string dir, string title, string key, string flightKey, CancellationToken ct)
        {
            try
            {
                await Concurrency.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    string cached = CachedPath(friendsFolder, title);
                    if (cached.Length > 0) return cached;
                    if (IsBackedOff(dir, key)) return "";

                    var (candidates, transientError) = await LookupCandidatesAsync(title, ct).ConfigureAwait(false);
                    if (transientError) { WriteNegative(dir, key, "error"); return ""; }
                    if (candidates.Count == 0) { WriteNegative(dir, key, "miss"); return ""; }

                    bool hadTransient = false;
                    foreach (var uri in candidates)
                    {
                        var (data, err) = await DownloadBytesAsync(uri, MaxImageBytes, ct).ConfigureAwait(false);
                        if (err) { hadTransient = true; continue; }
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
                    WriteNegative(dir, key, hadTransient ? "error" : "miss");
                    return "";
                }
                finally { Concurrency.Release(); }
            }
            catch (OperationCanceledException) { return ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or JsonException)
            {
                WriteNegative(dir, key, "error");
                return "";
            }
            finally { InFlight.TryRemove(flightKey, out _); }
        }

        static async Task<(List<Uri> Candidates, bool TransientError)> LookupCandidatesAsync(string title, CancellationToken ct)
        {
            var result = new List<Uri>();
            string query = Uri.EscapeDataString(title);
            var apiUri = new Uri($"https://en.wikipedia.org/w/api.php?action=query&format=json&generator=search&gsrsearch={query}&gsrlimit=5&prop=pageimages|description&piprop=thumbnail|original&pilicense=any&pithumbsize=500");
            var (body, transient) = await DownloadBytesAsync(apiUri, MaxApiBytes, ct).ConfigureAwait(false);
            if (transient || body == null) return (result, true);
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Object)
                    return (result, false);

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
                    if (score >= 15) scored.Add((score, index, thumb, orig));
                }

                foreach (var item in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Index).Take(2))
                    foreach (var u in BuildImageUrls(item.Thumb, item.Orig))
                        if (!result.Contains(u)) result.Add(u);
                return (result, false);
            }
            catch (JsonException) { return (result, false); }
        }

        public static int ScoreCandidate(string query, string pageTitle, string description, int searchIndex)
        {
            string qNorm = NormalizeForMatch(query);
            string pNorm = NormalizeForMatch(pageTitle);
            if (qNorm.Length == 0 || pNorm.Length == 0) return 0;

            int score = 0;
            if (pNorm == qNorm) score += 60;
            else if (pNorm.StartsWith(qNorm, StringComparison.Ordinal) || qNorm.StartsWith(pNorm, StringComparison.Ordinal)) score += 40;
            else
            {
                var qWords = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var pWords = pNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                int hit = qWords.Count(w => pWords.Contains(w));
                if (qWords.Length > 0) score += (int)(45.0 * hit / qWords.Length);
            }

            string d = description.ToLowerInvariant();
            if (d.Contains("video game") || d.Contains("fighting game") || d.Contains("racing game") || d.Contains("sports game") || d.Contains("platform game") || d.Contains("role-playing game") || d.Contains("action-adventure game"))
                score += 35;
            else if (d.Contains("game") && !d.Contains("series"))
                score += 15;
            if (d.Contains("disambiguation") || d.Contains("theme park") || d.Contains("attraction") || d.Contains("voice actor") || d.Contains("fictional character") || d.Contains("soundtrack") || d.Contains("film"))
                score -= 50;
            if (d.Contains("video game series"))
                score -= 15;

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
                // Strip tracking query params (e.g. ?utm_source=...)
                var clean = new UriBuilder(u) { Query = "" }.Uri;
                if (!IsAllowedUri(clean)) return;

                string path = clean.AbsolutePath;
                string lower = path.ToLowerInvariant();
                if (lower.EndsWith(".svg")) return;   // never download raw SVG XML

                if (lower.EndsWith(".webp"))
                {
                    // Wikimedia serves PNG renders of WebP files at /thumb/<h1/h2>/<file.webp>/<width>px-<file.webp>.png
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

        static async Task<(byte[]? Body, bool TransientError)> DownloadBytesAsync(Uri start, int maxBytes, CancellationToken ct)
        {
            Uri current = start;
            for (int hop = 0; hop <= MaxHops; hop++)
            {
                if (!IsAllowedUri(current)) return (null, false);
                await PaceAsync(ct).ConfigureAwait(false);
                FetchReply reply;
                try
                {
                    if (TransportForTest != null) reply = await TransportForTest(current, ct).ConfigureAwait(false);
                    else reply = await LiveGetAsync(current, maxBytes, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return (null, true); }

                int code = (int)reply.Status;
                if (code is >= 301 and <= 308 && reply.Location != null)
                {
                    current = reply.Location.IsAbsoluteUri ? reply.Location : new Uri(current, reply.Location);
                    continue;
                }
                if (reply.Status == HttpStatusCode.TooManyRequests || code is 502 or 503 or 504)
                {
                    var wait = reply.RetryAfter ?? TimeSpan.FromSeconds(30);
                    if (wait > TimeSpan.FromSeconds(120)) wait = TimeSpan.FromSeconds(120);
                    SetCooldown(wait);
                    return (null, true);
                }
                if (code < 200 || code >= 300) return (null, false);
                if (reply.Body.Length == 0 || reply.Body.Length > maxBytes) return (null, false);
                return (reply.Body, false);
            }
            return (null, false);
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

        static void SetCooldown(TimeSpan wait)
        {
            var until = DateTime.UtcNow + wait;
            if (until > _nextAllowedUtc) _nextAllowedUtc = until;
        }

        static async Task PaceAsync(CancellationToken ct)
        {
            if (SkipPacingForTest) return;
            await PaceLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var now = DateTime.UtcNow;
                if (_nextAllowedUtc > now)
                {
                    var delay = _nextAllowedUtc - now;
                    if (delay > TimeSpan.FromSeconds(5)) throw new HttpRequestException("rate limited");
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                _nextAllowedUtc = DateTime.UtcNow + MinRequestGap;
            }
            finally { PaceLock.Release(); }
        }

        /// <summary>Validates PNG or JPEG binary header and dimensions ([32..4096] px) before writing anything to disk.</summary>
        public static bool ValidateImage(byte[] data, out string ext)
        {
            ext = "";
            if (data == null || data.Length < 128 || data.Length > MaxImageBytes) return false;
            // PNG: 8-byte signature + IHDR chunk (4 len + "IHDR" + 4 width + 4 height)
            if (data.Length >= 24 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
                && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A
                && data[12] == (byte)'I' && data[13] == (byte)'H' && data[14] == (byte)'D' && data[15] == (byte)'R')
            {
                int w = ReadBe32(data, 16), h = ReadBe32(data, 20);
                if (w is >= MinDimension and <= MaxDimension && h is >= MinDimension and <= MaxDimension) { ext = ".png"; return true; }
                return false;
            }
            // JPEG: SOI (FF D8) + scan markers for SOF0/1/2/3/5/6/7/9/10/11/13/14/15
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            {
                int i = 2;
                while (i + 4 < data.Length)
                {
                    if (data[i] != 0xFF) return false;
                    while (i < data.Length && data[i] == 0xFF) i++;
                    if (i >= data.Length) return false;
                    byte marker = data[i++];
                    if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
                    if (marker is 0xD9 or 0xDA) break;
                    if (i + 2 > data.Length) return false;
                    int segLen = (data[i] << 8) | data[i + 1];
                    if (segLen < 2 || i + segLen > data.Length) return false;
                    bool isSof = marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
                    if (isSof && segLen >= 7)
                    {
                        int h = (data[i + 3] << 8) | data[i + 4];
                        int w = (data[i + 5] << 8) | data[i + 6];
                        if (w is >= MinDimension and <= MaxDimension && h is >= MinDimension and <= MaxDimension) { ext = ".jpg"; return true; }
                        return false;
                    }
                    i += segLen;
                }
            }
            return false;
        }

        static int ReadBe32(byte[] d, int off) => (d[off] << 24) | (d[off + 1] << 16) | (d[off + 2] << 8) | d[off + 3];

        static void PruneCache(string dir)
        {
            try
            {
                var files = Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg").Select(f => new FileInfo(f)).ToList();
                if (files.Count <= MaxCachedFiles) return;
                foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Count - MaxCachedFiles))
                    try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
