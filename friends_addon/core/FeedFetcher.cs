// SPDX-License-Identifier: GPL-3.0-or-later
// Feed fetcher and parsers for custom game release sources: github_releases, rss (RSS 2.0 + Atom), and json_feed.
// Always sets a polite User-Agent header (required by api.github.com), supports ETag / 304 Not Modified without parsing
// empty bodies, enforces request timeouts, and backs off cleanly on HTTP 403 / 429 responses.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace OpenSmash.FriendsCore
{
    public sealed record FeedFetchOutcome(bool NotModified, List<CatalogReleaseInput> Items, string? Etag, string? Cursor);

    public static class FeedFetcher
    {
        public const string UserAgent = "OpenSmashFriends/3.11 (+https://github.com/mainandmeasure/opensmash-friends)";
        public static TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
        const int MaxRetries = 2;
        const int MaxFeedBytes = 8 << 20;   // 8 MiB safety cap

        static readonly HttpClient SharedHttp = new(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>Optional test hook: (uri, ifNoneMatch, ct) => (status, body, etag, retryAfter).</summary>
        public static Func<Uri, string?, CancellationToken, Task<(HttpStatusCode Status, string Body, string? Etag, TimeSpan? RetryAfter)>>? TestTransport;
        public static bool SkipBackoffDelayForTest;

        /// <summary>
        /// Normalizes a game or release title into a lowercase deduplication key.
        /// Strips trademark symbols, trailing version tags (e.g. "v1.0.4", "(v0.2.14)"), and collapses separators.
        /// </summary>
        public static string NormalizeTitleKey(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            string cleaned = title
                .Replace("\u2122", "").Replace("\u00ae", "").Replace("\u00a9", "")
                .Replace("'", "").Replace("\u2019", "").Replace("`", "")
                .Trim();

            // Strip trailing parenthesized version like "(v0.2.14)"
            int open = cleaned.LastIndexOf('(');
            if (open > 0 && cleaned.EndsWith(")"))
            {
                string inner = cleaned[(open + 1)..^1].Trim();
                if (LooksLikeVersion(inner)) cleaned = cleaned[..open].Trim();
            }

            // Strip trailing bare version phrase like "MKW Recomp v0.2.14" or "Game - 1.2.3"
            var wsParts = cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (wsParts.Length >= 2 && LooksLikeVersion(wsParts[^1]))
            {
                int cut = cleaned.LastIndexOf(wsParts[^1], StringComparison.Ordinal);
                if (cut > 0) cleaned = cleaned[..cut].TrimEnd(' ', '\t', '-', '\u2014', ':');
            }

            var tokens = Regex.Split(cleaned.ToLowerInvariant(), @"[^a-z0-9]+")
                .Where(t => t.Length > 0)
                .ToList();
            if (tokens.Count > 1 && LooksLikeVersion(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
            return string.Join('-', tokens);
        }

        static bool LooksLikeVersion(string s)
        {
            string t = s.Trim();
            if (t.Length == 0) return false;
            bool startsV = t[0] is 'v' or 'V';
            string body = startsV ? t[1..] : t;
            if (body.Length == 0) return false;
            bool hasDigit = false, hasDot = false;
            foreach (char c in body)
            {
                if (char.IsAsciiDigit(c)) hasDigit = true;
                else if (c == '.') hasDot = true;
                else if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
            }
            return hasDigit && (hasDot || startsV);
        }

        static string? ExtractSha256Hint(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = Regex.Match(text, @"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        static string? ExtractVersionFromTitle(string title)
        {
            foreach (string tok in title.Split(new[] { ' ', '\t', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries))
                if (LooksLikeVersion(tok)) return tok;
            return null;
        }

        static bool HasImageExt(string s)
        {
            string clean = s.Split('?')[0].ToLowerInvariant();
            return clean.EndsWith(".png") || clean.EndsWith(".jpg") || clean.EndsWith(".jpeg") || clean.EndsWith(".webp");
        }

        static string? ExtractMarkdownImage(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = Regex.Match(text, @"!\[[^\]]*\]\((https?://[^\s)]+)\)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        static bool IsSafeHttpUrl(string? url, bool allowLoopbackHttp = false)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host)) return true;
            return allowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
        }

        /// <summary>True only for absolute HTTPS URLs with a non-empty host (safe for shell open).</summary>
        public static bool IsSafeHttpsUrl(string? url) => IsSafeHttpUrl(url, allowLoopbackHttp: false);

        /// <summary>True for absolute HTTPS URLs (or loopback HTTP during tests).</summary>
        public static bool IsSafeDownloadUrl(string? url, bool allowLoopbackHttp = false) => IsSafeHttpUrl(url, allowLoopbackHttp);

        static readonly HashSet<string> ReservedWinNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
        };

        /// <summary>Produces a guaranteed non-empty, safe single-segment child folder name for Easy Setup.</summary>
        public static string SafeFolderSlug(string? titleKey, long releaseId)
        {
            string raw = NormalizeTitleKey(titleKey ?? "");
            string clean = Regex.Replace(raw, @"[^a-z0-9-]+", "-").Trim('-');
            if (clean.Length > 48) clean = clean[..48].TrimEnd('-');
            if (clean.Length == 0 || ReservedWinNames.Contains(clean))
                clean = $"game-{Math.Abs(releaseId)}";
            return clean;
        }

        public static async Task<FeedFetchOutcome> FetchSourceAsync(string url, string kind, string? etag, CancellationToken ct)
        {
            if (!CatalogDb.IsValidKind(kind)) throw new ArgumentException("Unsupported feed kind: " + kind);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                throw new InvalidOperationException("Feed URL must use HTTPS (or loopback HTTP for tests).");

            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                HttpStatusCode status;
                string body = "";
                string? respEtag;
                TimeSpan? retryAfter;

                if (TestTransport != null)
                {
                    (status, body, respEtag, retryAfter) = await TestTransport(uri, etag, ct).ConfigureAwait(false);
                }
                else
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                    req.Headers.UserAgent.ParseAdd(UserAgent);
                    if (!string.IsNullOrWhiteSpace(etag)) req.Headers.TryAddWithoutValidation("If-None-Match", etag);

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(RequestTimeout);
                    using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                    status = resp.StatusCode;
                    respEtag = resp.Headers.ETag?.ToString();
                    retryAfter = resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date is { } dt ? dt - DateTimeOffset.UtcNow : null);

                    if (status != HttpStatusCode.NotModified && (int)status is >= 200 and < 300)
                    {
                        using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                        using var ms = new MemoryStream();
                        var buf = new byte[16384];
                        int total = 0, n;
                        while ((n = await stream.ReadAsync(buf, timeoutCts.Token).ConfigureAwait(false)) > 0)
                        {
                            total += n;
                            if (total > MaxFeedBytes) throw new InvalidOperationException("Feed response exceeded 8 MiB limit.");
                            ms.Write(buf, 0, n);
                        }
                        body = Encoding.UTF8.GetString(ms.ToArray());
                    }
                }

                if (status == HttpStatusCode.NotModified)
                    return new FeedFetchOutcome(true, new List<CatalogReleaseInput>(), respEtag, null);

                if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden && attempt < MaxRetries)
                {
                    if (!SkipBackoffDelayForTest)
                    {
                        double secs = retryAfter is { TotalSeconds: > 0 } ra ? Math.Min(30, ra.TotalSeconds) : Math.Min(8, Math.Pow(2, attempt + 1));
                        await Task.Delay(TimeSpan.FromSeconds(secs), ct).ConfigureAwait(false);
                    }
                    continue;
                }

                if ((int)status is < 200 or >= 300)
                    throw new HttpRequestException($"HTTP {(int)status} {status}");

                var items = kind switch
                {
                    "github_releases" => ParseGitHubReleases(body, url),
                    "rss" => ParseRss(body, url),
                    "json_feed" => ParseJsonFeed(body, url),
                    _ => throw new ArgumentException("Unsupported feed kind: " + kind)
                };
                string? cursor = items.Count > 0 ? items[0].SourcePostId : null;
                return new FeedFetchOutcome(false, items, respEtag, cursor);
            }

            throw new HttpRequestException("HTTP 429 rate limited after retries");
        }

        static readonly Regex JunkReleaseTag = new(@"\b(diag\d*|builder[-_ ]?parts?|toolchain|symbols|pdb|test[-_ ]?build|broken|nightly[-_ ]?test|canary[-_ ]?diag)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static bool IsJunkRelease(string? tag, string? name) =>
            (!string.IsNullOrEmpty(tag) && JunkReleaseTag.IsMatch(tag)) ||
            (!string.IsNullOrEmpty(name) && JunkReleaseTag.IsMatch(name));

        static string? RepoNameFromGitHubUrl(string url)
        {
            var m = Regex.Match(url, @"github\.com/(?:repos/)?[^/]+/([^/?#]+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        public static string? RepoSlugFromUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return null;
            string[] segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) && segs.Length >= 3 && segs[0].Equals("repos", StringComparison.OrdinalIgnoreCase))
                return segs[1] + "/" + segs[2];
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && segs.Length >= 2)
                return segs[0] + "/" + segs[1];
            return null;
        }

        /// <summary>
        /// Strictly validates a configured GitHub Releases API URL (https://api.github.com/repos/owner/repo/releases)
        /// and returns its canonical "owner/repo" slug, or null if the URL is not an exact trusted GitHub API releases endpoint.
        /// </summary>
        public static string? TrustedGitHubApiRepo(string? apiUrl)
        {
            if (string.IsNullOrWhiteSpace(apiUrl)) return null;
            if (!Uri.TryCreate(apiUrl.Trim(), UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return null;
            if (!uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)) return null;
            string[] segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length != 4 || !segs[0].Equals("repos", StringComparison.OrdinalIgnoreCase) || !segs[3].Equals("releases", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!Regex.IsMatch(segs[1], @"\A[A-Za-z0-9_.-]{1,60}\z") || !Regex.IsMatch(segs[2], @"\A[A-Za-z0-9_.-]{1,100}\z"))
                return null;
            return segs[1] + "/" + segs[2];
        }

        /// <summary>True only when a release asset download URL points to a trusted GitHub release asset host over HTTPS.</summary>
        public static bool IsTrustedGitHubAssetUrl(string? url)
        {
            if (!IsSafeHttpsUrl(url)) return false;
            var uri = new Uri(url!.Trim());
            if (!uri.IsDefaultPort) return false;
            return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);
        }

        static readonly (string Token, string GameTitle)[] KnownRecompTitles =
        {
            ("opensmash", "Super Smash Bros. Ultimate"),
            ("mkw-recomp", "Mario Kart World"),
            ("kar-ns2-recomp", "Kirby Air Riders"),
            ("kar-recomp", "Kirby Air Riders"),
            ("kirby-air-ride-recompiled", "Kirby Air Ride"),
            ("mtf-recompiled", "Mario Tennis Fever"),
            ("mtf recomp", "Mario Tennis Fever"),
            ("dkb-pc-recomp", "Donkey Kong Bananza"),
            ("heylisten", "The Legend of Zelda: Ocarina of Time"),
            ("shipwright", "The Legend of Zelda: Ocarina of Time"),
            ("ship of harkinian", "The Legend of Zelda: Ocarina of Time"),
            ("dewey delta", "The Legend of Zelda: Ocarina of Time"),
            ("zelda64recomp", "The Legend of Zelda: Majora's Mask"),
            ("2ship2harkinian", "The Legend of Zelda: Majora's Mask"),
            ("spaghettikart", "Mario Kart 64"),
            ("bolognese", "Mario Kart 64"),
            ("starship", "Star Fox 64"),
            ("barnard", "Star Fox 64"),
            ("ghostship", "Super Mario 64"),
            ("sm64coopdx", "Super Mario 64"),
            ("super-mario-64-recomp", "Super Mario 64"),
            ("banjorecomp", "Banjo-Kazooie"),
            ("banjotooierecompiled", "Banjo-Tooie"),
            ("unleashedrecomp", "Sonic Unleashed"),
            ("jak-project", "Jak and Daxter: The Precursor Legacy"),
            ("gta-vcs-recomp", "Grand Theft Auto: Vice City Stories"),
            ("super-smash-bros-recomp", "Super Smash Bros."),
            ("goemon64recomp", "Mystical Ninja Starring Goemon"),
            ("dino-recomp", "Dinosaur Planet"),
        };

        /// <summary>
        /// Resolves the actual game title for a Catalog release card face (hiding raw recomp/release codenames like
        /// "mkw-recomp", "Dewey Delta 9.3.3", "Bolognese Alfa 1.0.0", "Starship - Barnard Alfa", "MTF Recomp v1.1.0", "HeyListen v0.4.4").
        /// Underlying technical release title and repo slug remain available on CatalogReleaseRow for Details / Easy Setup.
        /// </summary>
        public static string ResolveGameTitle(CatalogReleaseRow rel)
        {
            string probe = $"{rel.SourceUrl} {rel.SourceName} {rel.Title}".ToLowerInvariant();
            foreach (var (token, gameTitle) in KnownRecompTitles)
                if (probe.Contains(token, StringComparison.OrdinalIgnoreCase)) return gameTitle;

            // For single-repo GitHub sources, the source name is usually the game title while rel.Title is a release tag/codename
            if (rel.SourceKind == "github_releases" && !string.IsNullOrWhiteSpace(rel.SourceName)
                && !rel.SourceName.StartsWith("GitHub", StringComparison.OrdinalIgnoreCase)
                && !rel.SourceName.Contains("Releases", StringComparison.OrdinalIgnoreCase))
            {
                return rel.SourceName.Trim();
            }

            // Strip trailing version / recomp noise from custom RSS/JSON feed titles
            string cleaned = Regex.Replace(rel.Title, @"\s*[-–—]?\s*\bv?\d+(\.\d+){1,3}(?:[-_a-z0-9]*)?\b\s*$", "", RegexOptions.IgnoreCase).Trim();
            return cleaned.Length > 0 ? cleaned : rel.Title;
        }

        public static List<CatalogReleaseInput> ParseGitHubReleases(string json, string sourceUrl)
        {
            var result = new List<CatalogReleaseInput>();
            using var doc = JsonDocument.Parse(json);
            var nodes = doc.RootElement.ValueKind switch
            {
                JsonValueKind.Array => doc.RootElement.EnumerateArray().ToList(),
                JsonValueKind.Object => new List<JsonElement> { doc.RootElement },
                _ => new List<JsonElement>()
            };

            // If there is at least one non-prerelease stable release in the feed, prefer stable releases
            bool hasStable = nodes.Any(el =>
                !(el.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) &&
                !(el.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) &&
                !IsJunkRelease(
                    el.TryGetProperty("tag_name", out var tg) ? tg.GetString() : null,
                    el.TryGetProperty("name", out var nm) ? nm.GetString() : null));

            string? repoFallback = RepoNameFromGitHubUrl(sourceUrl);

            foreach (var el in nodes)
            {
                if (el.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True) continue;
                bool isPre = el.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True;
                string? tag = el.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
                string? name = el.TryGetProperty("name", out var nameProp) ? nameProp.GetString()?.Trim() : null;
                if (IsJunkRelease(tag, name)) continue;
                if (hasStable && isPre) continue;

                string postId = el.TryGetProperty("id", out var idProp)
                    ? idProp.ValueKind == JsonValueKind.Number ? idProp.GetRawText() : idProp.GetString() ?? ""
                    : "";
                if (string.IsNullOrEmpty(postId)) postId = tag ?? "";
                if (string.IsNullOrEmpty(postId)) continue;

                string title = !string.IsNullOrEmpty(name) ? name! : (!string.IsNullOrEmpty(tag) ? tag! : "Untitled Release");
                // If release title is just a bare version tag like "v0.1.27" or "Release 0.4.4", group under repo project key
                string rawKey = NormalizeTitleKey(title);
                bool bareTagTitle = LooksLikeVersion(title) || rawKey.Length == 0 || rawKey is "release" or "latest" or "update" || LooksLikeVersion(rawKey);
                string titleKey = bareTagTitle && !string.IsNullOrEmpty(repoFallback)
                    ? NormalizeTitleKey(repoFallback)
                    : rawKey;
                if (bareTagTitle && !string.IsNullOrEmpty(repoFallback)) title = repoFallback;
                string htmlUrl = el.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? "" : "";
                if (!IsSafeHttpUrl(htmlUrl, allowLoopbackHttp: true)) htmlUrl = IsSafeHttpUrl(sourceUrl, allowLoopbackHttp: true) ? sourceUrl : "";
                if (htmlUrl.Length == 0) continue;
                string? body = el.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;
                string? publishedAt = el.TryGetProperty("published_at", out var pubProp) ? pubProp.GetString() : null;
                string? updatedAt = el.TryGetProperty("updated_at", out var updProp) ? updProp.GetString() : null;

                string? downloadUrl = null, assetDigest = null, coverUrl = null;
                if (el.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    var assets = new List<(string Name, string Url, string? Digest)>();
                    foreach (var a in assetsProp.EnumerateArray())
                    {
                        string aName = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                        string aUrl = a.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
                        string? aDig = a.TryGetProperty("digest", out var ad) ? ad.GetString() : null;
                        if (aUrl.Length > 0) assets.Add((aName, aUrl, aDig));
                    }

                    var chosen = assets.FirstOrDefault(a =>
                    {
                        string low = a.Name.ToLowerInvariant();
                        return low.EndsWith(".zip") && (low.Contains("win") || low.Contains("x64") || low.Contains("pc"));
                    });
                    if (string.IsNullOrEmpty(chosen.Url)) chosen = assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(chosen.Url) && assets.Count > 0) chosen = assets[0];
                    if (!string.IsNullOrEmpty(chosen.Url) && IsSafeHttpUrl(chosen.Url, allowLoopbackHttp: true))
                    {
                        downloadUrl = chosen.Url;
                        assetDigest = chosen.Digest;
                    }

                    var imgAsset = assets.FirstOrDefault(a => HasImageExt(a.Name) && (a.Name.Contains("cover", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("boxart", StringComparison.OrdinalIgnoreCase)));
                    if (string.IsNullOrEmpty(imgAsset.Url)) imgAsset = assets.FirstOrDefault(a => HasImageExt(a.Name));
                    if (!string.IsNullOrEmpty(imgAsset.Url) && IsSafeHttpUrl(imgAsset.Url, allowLoopbackHttp: true)) coverUrl = imgAsset.Url;
                }

                coverUrl ??= ExtractMarkdownImage(body);
                string? sha256 = ExtractSha256Hint(assetDigest) ?? ExtractSha256Hint(body);

                result.Add(new CatalogReleaseInput
                {
                    SourcePostId = postId,
                    SourceUrl = htmlUrl,
                    Title = title,
                    TitleKey = titleKey,
                    Version = tag,
                    DownloadUrl = downloadUrl,
                    Sha256 = sha256,
                    PublishedAt = publishedAt,
                    ModifiedAt = updatedAt ?? publishedAt,
                    CoverUrl = coverUrl,
                    RawJson = el.GetRawText(),
                });
            }

            return result;
        }

        public static List<CatalogReleaseInput> ParseRss(string xml, string sourceUrl)
        {
            var result = new List<CatalogReleaseInput>();
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 << 20 };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var doc = XDocument.Load(reader);
            if (doc.Root == null) return result;

            var entries = doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry");
            foreach (var item in entries)
            {
                string? Elem(params string[] names) =>
                    item.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))?.Value?.Trim();

                string title = Elem("title") ?? "";
                string link = Elem("link") ?? "";
                if (link.Length == 0)
                {
                    var linkEl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && e.Attribute("href") != null && (e.Attribute("rel")?.Value ?? "alternate") != "enclosure");
                    link = linkEl?.Attribute("href")?.Value?.Trim() ?? "";
                }
                string guid = Elem("guid", "id") ?? "";
                string postId = guid.Length > 0 ? guid : (link.Length > 0 ? link : title);
                if (postId.Length == 0 || title.Length == 0) continue;

                string? downloadUrl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "enclosure")?.Attribute("url")?.Value?.Trim();
                if (string.IsNullOrEmpty(downloadUrl))
                    downloadUrl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && e.Attribute("rel")?.Value == "enclosure")?.Attribute("href")?.Value?.Trim();

                string? coverUrl = item.Elements()
                    .Where(e => e.Name.LocalName is "thumbnail" or "content")
                    .Select(e => e.Attribute("url")?.Value?.Trim())
                    .FirstOrDefault(u => !string.IsNullOrEmpty(u) && HasImageExt(u!));

                string? pubDate = Elem("pubDate", "published");
                string? updated = Elem("updated");
                string? desc = Elem("description", "summary", "content");
                string? sha256 = ExtractSha256Hint(desc);
                string? version = ExtractVersionFromTitle(title);

                string rawJson = JsonSerializer.Serialize(new
                {
                    guid = postId,
                    title,
                    link,
                    published_at = pubDate,
                    modified_at = updated ?? pubDate,
                    download_url = downloadUrl,
                    cover_url = coverUrl
                });

                string safeSourceUrl = IsSafeHttpUrl(link, allowLoopbackHttp: true) ? link : (IsSafeHttpUrl(sourceUrl, allowLoopbackHttp: true) ? sourceUrl : "");
                if (safeSourceUrl.Length == 0) continue;
                if (!IsSafeHttpUrl(downloadUrl, allowLoopbackHttp: true)) downloadUrl = null;
                if (!IsSafeHttpUrl(coverUrl, allowLoopbackHttp: true)) coverUrl = null;

                result.Add(new CatalogReleaseInput
                {
                    SourcePostId = postId,
                    SourceUrl = safeSourceUrl,
                    Title = title,
                    TitleKey = NormalizeTitleKey(title),
                    Version = version,
                    DownloadUrl = downloadUrl,
                    Sha256 = sha256,
                    PublishedAt = pubDate,
                    ModifiedAt = updated ?? pubDate,
                    CoverUrl = coverUrl,
                    RawJson = rawJson,
                });
            }
            return result;
        }

        public static List<CatalogReleaseInput> ParseJsonFeed(string json, string sourceUrl)
        {
            var result = new List<CatalogReleaseInput>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in itemsProp.EnumerateArray())
            {
                string postId = item.TryGetProperty("id", out var idProp) ? idProp.GetString()?.Trim() ?? "" : "";
                if (postId.Length == 0) continue;

                string title = item.TryGetProperty("title", out var tProp) ? tProp.GetString()?.Trim() ?? "Untitled Entry" : "Untitled Entry";
                string url = item.TryGetProperty("url", out var uProp) ? uProp.GetString()?.Trim() ?? sourceUrl : sourceUrl;
                string? pub = item.TryGetProperty("date_published", out var pProp) ? pProp.GetString() : null;
                string? mod = item.TryGetProperty("date_modified", out var mProp) ? mProp.GetString() : null;
                string? ver = item.TryGetProperty("version", out var vProp) ? vProp.GetString() : ExtractVersionFromTitle(title);
                string? img = item.TryGetProperty("image", out var iProp) ? iProp.GetString() : null;
                if (string.IsNullOrEmpty(img) && item.TryGetProperty("banner_image", out var bProp)) img = bProp.GetString();

                string? downloadUrl = null;
                if (item.TryGetProperty("attachments", out var attProp) && attProp.ValueKind == JsonValueKind.Array)
                {
                    string? firstUrl = null;
                    foreach (var a in attProp.EnumerateArray())
                    {
                        string aUrl = a.TryGetProperty("url", out var au) ? au.GetString() ?? "" : "";
                        string mime = a.TryGetProperty("mime_type", out var am) ? am.GetString() ?? "" : "";
                        if (aUrl.Length == 0) continue;
                        firstUrl ??= aUrl;
                        if (aUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || mime == "application/zip") { downloadUrl = aUrl; break; }
                    }
                    downloadUrl ??= firstUrl;
                }

                string? shaField = item.TryGetProperty("sha256", out var sProp) ? sProp.GetString() : null;
                string? contentText = item.TryGetProperty("content_text", out var cProp) ? cProp.GetString() : null;
                string? summary = item.TryGetProperty("summary", out var sumProp) ? sumProp.GetString() : null;
                string? sha256 = ExtractSha256Hint(shaField) ?? ExtractSha256Hint(contentText) ?? ExtractSha256Hint(summary);

                string safeUrl = IsSafeHttpUrl(url, allowLoopbackHttp: true) ? url : (IsSafeHttpUrl(sourceUrl, allowLoopbackHttp: true) ? sourceUrl : "");
                if (safeUrl.Length == 0) continue;
                if (!IsSafeHttpUrl(downloadUrl, allowLoopbackHttp: true)) downloadUrl = null;
                if (!IsSafeHttpUrl(img, allowLoopbackHttp: true)) img = null;

                result.Add(new CatalogReleaseInput
                {
                    SourcePostId = postId,
                    SourceUrl = safeUrl,
                    Title = title,
                    TitleKey = NormalizeTitleKey(title),
                    Version = ver,
                    DownloadUrl = downloadUrl,
                    Sha256 = sha256,
                    PublishedAt = pub,
                    ModifiedAt = mod ?? pub,
                    CoverUrl = img,
                    RawJson = item.GetRawText(),
                });
            }
            return result;
        }
    }
}
