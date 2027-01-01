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
        public static bool IsSafeDownloadUrl(string? url, bool allowLoopbackHttp = false)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0) return false;
            if (allowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) return true;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.IsLoopback ||
                uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') || IsBlockedAdHost(uri.IdnHost)) return false;
            // A gateway or unsupported redirect target is never a confirmed transfer.
            string host = uri.IdnHost.TrimEnd('.');
            foreach (var domain in UnresolvedHosts)
                if (host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        static readonly string[] UnresolvedHosts = { "zovo.to", "paste.fitgirl-repacks.site", "filecrypt.cc", "up-4ever.net" };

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

        internal static Uri FeedEndpoint(Uri source, string kind)
        {
            // Steam's outbound-link warning is HTML, not the feed linked by its u parameter.
            for (int depth = 0; depth < 3 && source.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
                && source.AbsolutePath.TrimEnd('/') == "/linkfilter"; depth++)
            {
                string? target = source.Query.TrimStart('?').Split('&')
                    .FirstOrDefault(part => part.StartsWith("u=", StringComparison.Ordinal));
                if (target == null || !Uri.TryCreate(Uri.UnescapeDataString(target[2..]), UriKind.Absolute, out var next)
                    || next.Scheme != Uri.UriSchemeHttps || next.UserInfo.Length != 0)
                    throw new FormatException("Steam source link must contain a valid HTTPS feed URL.");
                source = next;
            }
            if (source.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
                && source.AbsolutePath.TrimEnd('/') == "/linkfilter")
                throw new FormatException("Too many nested Steam source links.");
            if (source.Query.Length != 0) return source; // Preserve custom feed filters.
            return (kind, source.Host.ToLowerInvariant(), source.AbsolutePath.TrimEnd('/')) switch
            {
                ("rss", "nxbrew.net" or "dodi-repacks.site", "") => new Uri(source, "/feed/"),
                ("rss", "romslab.com", "" or "/category/switch-games-1") => new Uri(source, "/category/switch-games-1/feed/"),
                ("rss", "www.ziperto.com" or "ziperto.com", "" or "/home") => new Uri(source, "/feed/"),
                ("json_feed", "sakurashop.st", "") => new Uri(source, "/data/games.json"),
                _ => source
            };
        }

        static List<CatalogReleaseInput> ReadShopIndex(string body)
        {
            using var doc=JsonDocument.Parse(body);
            if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new FormatException("Invalid Sakura game index");
            var games=new Dictionary<string,CatalogReleaseInput>();
            foreach(var game in doc.RootElement.EnumerateArray()){
                if(game.ValueKind!=JsonValueKind.Object)continue;
                string Field(string key)=>game.TryGetProperty(key,out var value)?value.ToString().Trim():"";
                string slug=Field("slug"),title=Field("name"),id=Field("id");
                if(slug.Length==0)slug=id.ToLowerInvariant();
                if(title.Length==0 || !Regex.IsMatch(slug,@"\A[a-zA-Z0-9_-]{1,250}\z"))continue;
                if(id.Length==0)id=slug;
                string icon=Field("icon");
                games[id]=new CatalogReleaseInput {SourcePostId=id,Title=title,TitleKey=NormalizeTitleKey(title),
                    SourceUrl="https://sakurashop.st/games/"+slug,PublishedAt=Field("releaseDate"),
                    CoverUrl=Regex.IsMatch(icon,@"\Ahttps://img-eshop\.cdn\.nintendo\.net/i/[a-f0-9]{64}\.jpg\z")?icon:null,
                    RawJson=JsonSerializer.Serialize(new {platform="Nintendo Switch",id,slug})};
            }
            if(games.Count==0)throw new FormatException("Sakura Shop returned no game metadata");
            return games.Values.ToList();
        }

        static List<CatalogReleaseInput> ReadSteamRipIndex(string html)
        {
            var listings=new Dictionary<string,CatalogReleaseInput>();
            foreach(Match m in Regex.Matches(html,@"<a\s+[^>]{0,350}?href=[""'](?:https://steamrip\.com/|/)?([a-z0-9-]+-free-download[a-z0-9-]*)/?[""'][^>]{0,350}>([^<]{1,450})</a>",RegexOptions.IgnoreCase)){
                string slug=m.Groups[1].Value;
                string title=Regex.Replace(WebUtility.HtmlDecode(m.Groups[2].Value),@"(?i)\s+(?:Free Download|\(Build \d+).*$","").Trim();
                if(title.Length>0)listings[slug]=new CatalogReleaseInput{SourcePostId=slug,Title=title,TitleKey=NormalizeTitleKey(title),SourceUrl="https://steamrip.com/"+slug+"/"};
            }
            if(listings.Count==0)throw new FormatException("SteamRIP returned no public game listings");
            return listings.Values.ToList();
        }

        public static async Task<FeedFetchOutcome> FetchSourceAsync(string url, string kind, string? etag, CancellationToken ct, string? previousCursor = null)
        {
            if (!CatalogDb.IsValidKind(kind)) throw new ArgumentException("Unsupported feed kind: " + kind);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                throw new InvalidOperationException("Feed URL must use HTTPS (or loopback HTTP for tests).");

            uri = FeedEndpoint(uri, kind);
            url = uri.AbsoluteUri;
            if (kind == "json_feed" && uri.AbsolutePath.TrimEnd('/').EndsWith("/wp-json/wp/v2/posts", StringComparison.OrdinalIgnoreCase))
                return await FetchWordPressAsync(uri, previousCursor, ct).ConfigureAwait(false);
            if (kind == "json_feed" && uri.Host.Contains("elamigos.site", StringComparison.OrdinalIgnoreCase))
                return await FetchHtmlListAsync(uri, etag, ct).ConfigureAwait(false);

            var (body, respEtag, _) = await ReadPageAsync(uri, etag, ct).ConfigureAwait(false);
            if (body == null) return new FeedFetchOutcome(true, new(), respEtag, null);
            var items = kind switch
            {
                "github_releases" => ParseGitHubReleases(body, url),
                "rss" => ParseRss(body, url),
                "json_feed" when uri.AbsoluteUri=="https://sakurashop.st/data/games.json" => ReadShopIndex(body),
                "json_feed" when uri.AbsoluteUri=="https://steamrip.com/" => ReadSteamRipIndex(body),
                "json_feed" => ParseJsonFeed(body, url),
                _ => throw new ArgumentException("Unsupported feed kind: " + kind)
            };
            string? cursor = items.Count > 0 ? items[0].SourcePostId : null;
            return new FeedFetchOutcome(false, items, respEtag, cursor);
        }

        static async Task<FeedFetchOutcome> FetchHtmlListAsync(Uri uri, string? etag, CancellationToken ct)
        {
            var (body, responseEtag, _) = await ReadPageAsync(uri, etag, ct).ConfigureAwait(false);
            return body == null
                ? new FeedFetchOutcome(true, new(), responseEtag, null)
                : new FeedFetchOutcome(false, ParseElAmigosList(body, uri.AbsoluteUri), responseEtag, null);
        }

        static readonly Regex ElAmigosDateOrLink = new(
            @"(?<date>\b\d{1,2}\.\d{1,2}\.\d{4}\b)|<a\b[^>]{0,4096}?\bhref\s*=\s*[""'](?<url>[^""'<>]*?/data/[^""'<>]+?\.html(?:\?[^""'<>]*)?)[""'][^>]*>(?<title>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(750));

        public static List<CatalogReleaseInput> ParseElAmigosList(string html, string sourceUrl)
        {
            var result = new List<CatalogReleaseInput>();
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
                !(source.Host.Equals("elamigos.site", StringComparison.OrdinalIgnoreCase) || source.Host.EndsWith(".elamigos.site", StringComparison.OrdinalIgnoreCase)))
                return result;

            string? currentDate = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in ElAmigosDateOrLink.Matches(html))
            {
                if (match.Groups["date"].Success)
                {
                    if (DateTime.TryParseExact(match.Groups["date"].Value, "d.M.yyyy", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var date))
                        currentDate = date.ToString("yyyy-MM-dd'T'12:00:00", System.Globalization.CultureInfo.InvariantCulture);
                    continue;
                }
                string href = WebUtility.HtmlDecode(match.Groups["url"].Value.Trim());
                if (!Uri.TryCreate(source, href, out var link) || !IsSafeHttpsUrl(link.AbsoluteUri) ||
                    !(link.Host.Equals("elamigos.site", StringComparison.OrdinalIgnoreCase) || link.Host.EndsWith(".elamigos.site", StringComparison.OrdinalIgnoreCase)))
                    continue;
                string slug = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(link.AbsolutePath)).Trim();
                if (slug.Length == 0 || !seen.Add(slug)) continue;
                string title = Regex.Replace(match.Groups["title"].Value, @"<[^>]{0,4096}>", " ");
                title = WebUtility.HtmlDecode(Regex.Replace(title, @"\s+", " ")).Trim();
                title = Regex.Replace(title, @"\s*DOWNLOAD\s*$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
                if (title.Length == 0) title = slug;
                result.Add(new CatalogReleaseInput
                {
                    SourcePostId = slug,
                    SourceUrl = link.AbsoluteUri,
                    Title = title,
                    TitleKey = RepackTitleKey(title),
                    PublishedAt = currentDate,
                    ModifiedAt = currentDate,
                    RawJson = JsonSerializer.Serialize(new { slug })
                });
            }
            return result.OrderByDescending(item => item.PublishedAt ?? "", StringComparer.Ordinal)
                .ThenBy(item => item.TitleKey, StringComparer.Ordinal).ToList();
        }

        static async Task<(string? Body, string? Etag, int? Pages)> ReadPageAsync(Uri uri, string? etag, CancellationToken ct)
        {
            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                int? pages = null;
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
                    if(uri.AbsoluteUri=="https://steamrip.com/")req.Headers.Accept.ParseAdd("text/html");
                    if (!string.IsNullOrWhiteSpace(etag)) req.Headers.TryAddWithoutValidation("If-None-Match", etag);

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(RequestTimeout);
                    using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                    status = resp.StatusCode;
                    if (resp.Headers.TryGetValues("X-WP-TotalPages", out var values) &&
                        int.TryParse(values.FirstOrDefault(), out int count) && count >= 0) pages = count;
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
                    return (null, respEtag, pages);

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

                return (body, respEtag, pages);
            }
            throw new HttpRequestException("HTTP 429 rate limited after retries");
        }

        static string WithQuery(Uri uri, params (string Key, string? Value)[] changes)
        {
            var kept = new List<string>();
            if (uri.Query.Length > 1)
            {
                foreach (string part in uri.Query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    string key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
                    if (changes.Any(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))) continue;
                    kept.Add(part);
                }
            }
            foreach (var change in changes)
            {
                if (change.Value is null) continue;
                kept.Add(Uri.EscapeDataString(change.Key) + "=" + Uri.EscapeDataString(change.Value));
            }
            string path = uri.GetLeftPart(UriPartial.Path);
            return kept.Count == 0 ? path : path + "?" + string.Join("&", kept);
        }

        static async Task<FeedFetchOutcome> FetchWordPressAsync(Uri feed, string? cursor, CancellationToken ct)
        {
            var posts = new Dictionary<string, CatalogReleaseInput>(StringComparer.Ordinal);
            // Replay the boundary second so posts with identical timestamps survive paging.
            var utc = System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal;
            bool resume = DateTimeOffset.TryParse(cursor, System.Globalization.CultureInfo.InvariantCulture, utc, out var latest)
                          && latest > DateTimeOffset.MinValue.AddSeconds(1);
            string? after = resume ? latest.AddSeconds(-1).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) : null;
            async Task<bool> Read(int page, bool modified)
            {
                if ((page > 1 || modified) && !SkipBackoffDelayForTest)
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                var uri = new Uri(WithQuery(feed, ("orderby", modified ? "modified" : "date"),
                    ("order", modified ? "desc" : "asc"), ("per_page", "100"),
                    ("page", page.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("after", modified ? null : after)));
                var (body, _, total) = await ReadPageAsync(uri, null, ct).ConfigureAwait(false);
                var items = ParseWordPressPosts(body ?? throw new HttpRequestException("Unexpected 304"), feed.AbsoluteUri);
                foreach (var post in items)
                {
                    posts[post.SourcePostId] = post;
                    if (!modified && DateTimeOffset.TryParse(post.PublishedAt, System.Globalization.CultureInfo.InvariantCulture, utc, out var date)
                        && date > latest) latest = date;
                }
                return total.HasValue ? page < total : items.Count >= 100;
            }

            // Bound memory and requests during initial import. Next sync resumes from the committed date.
            for (int page = 1; page <= 10; page++)
                if (!await Read(page, false).ConfigureAwait(false)) break;
            // Older edited entries must never advance the publication checkpoint.
            await Read(1, true).ConfigureAwait(false);
            return new(false, posts.Values.ToList(), null, latest == DateTimeOffset.MinValue ? null :
                latest.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        }

        public static bool IsZipPackage(string? url) => IsSafeHttpsUrl(url) &&
            new Uri(url!).AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        static readonly Regex ArchiveName = new(@"\.(?:(zip|rar|7z)(?:\.\d{3,5})?|r\d{2,3}|nsp|xci|nsz|xcz)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static string ArchiveFileName(Uri uri)
        {
            var name = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (ArchiveName.IsMatch(name)) return name;
            // Some mirrors put the original filename after the fragment. The request URL stays unchanged.
            return uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : name;
        }

        static readonly string[] BlockedAdRedirectDomains =
        {
            "link-vault.org",
            "helloword123.uk",
            "addlayer.io",
            "ad-maven.com",
            "linkvertise.com",
            "loot-link.com",
            "lootdest.org",
            "work.ink",
            "shrinkme.io",
            "ouo.io",
            "bc.vc"
        };

        /// <summary>True for known ad-locker / popunder redirector domains (including subdomains) that cannot be safely distinguished from ads.</summary>
        public static bool IsBlockedAdHost(string? host)
        {
            if (string.IsNullOrWhiteSpace(host)) return true;
            string clean = host.Trim().TrimEnd('.').ToLowerInvariant();
            foreach (string bad in BlockedAdRedirectDomains)
            {
                if (clean == bad || clean.EndsWith("." + bad, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static bool IsAllowedSameSiteNavigation(Uri source, Uri target)
        {
            if (!target.IsAbsoluteUri || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || target.IsLoopback ||
                target.UserInfo.Length != 0 || target.HostNameType != UriHostNameType.Dns || !target.Host.Contains('.') ||
                IsBlockedAdHost(target.Host))
                return false;
            static string StripWww(string h) => h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h;
            return string.Equals(StripWww(source.Host), StripWww(target.Host), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsArchiveLink(string? url) => IsSafeDownloadUrl(url) && ArchiveName.IsMatch(ArchiveFileName(new Uri(url!)));

        public static List<Uri> ArchiveLinks(string html, Uri page)
        {
            var links = new List<Uri>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(html, @"<a\b[^>]{0,4096}?\s+href\s*=\s*[""']([^""'<>]{1,4096})[""']",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                if (!Uri.TryCreate(page, WebUtility.HtmlDecode(m.Groups[1].Value), out var file) ||
                    file.Scheme != Uri.UriSchemeHttps || file.IsLoopback || file.UserInfo.Length != 0 || !file.IsDefaultPort ||
                    !IsArchiveLink(file.AbsoluteUri) || !seen.Add(file.AbsoluteUri)) continue;
                links.Add(file);
                if (links.Count == 1000) break;
            }
            return links;
        }

        public static async Task<List<Uri>> FindFilesAsync(string url, CancellationToken ct)
        {
            if (!IsSafeHttpsUrl(url)) return new();
            var page = new Uri(url);
            if (page.IsLoopback || page.UserInfo.Length > 0 || !page.IsDefaultPort) return new();
            if (IsArchiveLink(url)) return new() { page };
            var (body, _, _) = await ReadPageAsync(page, null, ct).ConfigureAwait(false);
            return ArchiveLinks(body ?? "", page);
        }

        public static async Task<IReadOnlyList<Uri>> FindGatewayListingsAsync(Uri source, GatewayListing profile, CancellationToken ct)
        {
            if (!profile.MatchesSource(source)) return Array.Empty<Uri>();
            var (body, _, _) = await ReadPageAsync(source, null, ct).ConfigureAwait(false);
            return profile.FindListingLinks(body ?? "").ToArray();
        }

        static readonly HashSet<string> RepackTail = new(StringComparer.Ordinal)
        {
            "dlc", "dlcs", "bonus", "bonuses", "ost", "soundtrack", "edition", "supporter", "pack", "bundle"
        };

        static string RepackTitleKey(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            string s = WebUtility.HtmlDecode(title).Trim();
            s = Regex.Replace(s, @"\[[^\]]*\]|\([^)]*\)", " ");
            var cut = Regex.Match(s, @"(?:,\s*|\s+)(?=v\d|\bbuild\b)", RegexOptions.IgnoreCase);
            if (cut.Success) s = s[..cut.Index];
            var tokens = Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(t => t.Length > 0).ToList();
            while (tokens.Count > 1 && RepackTail.Contains(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
            return tokens.Count == 0 ? NormalizeTitleKey(title) : string.Join('-', tokens);
        }

        public static List<CatalogReleaseInput> ParseWordPressPosts(string json, string sourceUrl)
        {
            var result = new List<CatalogReleaseInput>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new JsonException("Expected an array of WordPress posts.");
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                string postId = "";
                if (el.TryGetProperty("id", out var idProp))
                    postId = idProp.ValueKind == JsonValueKind.Number ? idProp.GetRawText() : idProp.ValueKind == JsonValueKind.String ? idProp.GetString()?.Trim() ?? "" : "";
                if (postId.Length == 0) continue;

                string title = "";
                if (el.TryGetProperty("title", out var titleProp))
                {
                    if (titleProp.ValueKind == JsonValueKind.Object && titleProp.TryGetProperty("rendered", out var rendered) && rendered.ValueKind == JsonValueKind.String)
                        title = rendered.GetString() ?? "";
                    else if (titleProp.ValueKind == JsonValueKind.String)
                        title = titleProp.GetString() ?? "";
                }
                title = WebUtility.HtmlDecode(title).Trim();
                if (title.Length == 0) title = "Untitled";

                string link = sourceUrl;
                if (el.TryGetProperty("link", out var linkProp) && linkProp.ValueKind == JsonValueKind.String)
                    link = linkProp.GetString() ?? sourceUrl;
                string? published = el.TryGetProperty("date_gmt", out var dateProp) ? dateProp.GetString() : null;
                string? modified = el.TryGetProperty("modified_gmt", out var modProp) ? modProp.GetString() : null;

                result.Add(new CatalogReleaseInput
                {
                    SourcePostId = postId,
                    SourceUrl = IsSafeHttpUrl(link, true) ? link : sourceUrl,
                    Title = title,
                    TitleKey = RepackTitleKey(title),
                    Version = null,
                    DownloadUrl = null,
                    Sha256 = null,
                    PublishedAt = published,
                    ModifiedAt = modified ?? published,
                    CoverUrl = null,
                    RawJson = el.GetRawText()
                });
            }
            return result;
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
        static readonly Regex CatalogSuffix = new(
            @"(?:\s+|,\s*)(?:[-–—:]\s*)?(?:\(?v(?:er(?:sion)?\.?\s*)?\d+(?:\.\d+|[a-z]\b)|\(?build\s*#?\d+|\+ ?(?:\d+\s+|all\s+)?(?:dlcs?|bonus|updates?|ost|soundtrack|switch\s*2?\s+emulator|multiplayer|online)\b|\[[^\]]*(?:repack|gamedrive|fitgirl|dodi|elamigos|steamrip)[^\]]*\]|\((?:yuzu|ryujinx|switch|recompiled for pc|multi\d+|19\d\d\)|20\d\d\))|(?:digital\s+)?(?:deluxe|ultimate|gold|collector['’]s|complete|definitive|game of the year|premium|standard|special|anniversary)\s+edition\b).*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(120));

        internal static string ConsoleOf(CatalogReleaseRow row)
        {
            string platform = "";
            if (row.RawJson.Contains("\"platform\"", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(row.RawJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("platform", out var value))
                        platform = value.ToString();
                }
                catch (JsonException) { }
            }
            if (Regex.IsMatch(platform, @"switch\s*2|^ns2$", RegexOptions.IgnoreCase)) return "Nintendo Switch 2";
            if (platform.Contains("switch", StringComparison.OrdinalIgnoreCase) || platform == "NSW") return "Nintendo Switch";
            if (row.SourceKind == "github_releases") return CatalogExtras.Match(row) is {Platform.Length:>0} app ? app.Platform : "PC";
            if (Regex.IsMatch(row.Title, @"\bSwitch\s*2\b", RegexOptions.IgnoreCase)) return "Nintendo Switch 2";
            if (row.SourceName.Equals("NSWVault", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(row.Title, @"\b(?:Nintendo Switch|Yuzu|Ryujinx|NSP|XCI)\b", RegexOptions.IgnoreCase)) return "Nintendo Switch";
            return "PC";
        }

        public static string ResolveGameTitle(CatalogReleaseRow rel)
        {
            if(CatalogExtras.Match(rel) is {Title.Length:>0} app)return app.Title;
            string probe = $"{rel.SourceUrl} {rel.SourceName} {rel.Title}".ToLowerInvariant();
            if (rel.SourceKind == "github_releases" || probe.Contains("github.com/"))
            foreach (var (token, gameTitle) in KnownRecompTitles)
                if (probe.Contains(token, StringComparison.OrdinalIgnoreCase)) return gameTitle;

            // For single-repo GitHub sources, the source name is usually the game title while rel.Title is a release tag/codename
            if (rel.SourceKind == "github_releases" && !string.IsNullOrWhiteSpace(rel.SourceName)
                && !rel.SourceName.StartsWith("GitHub", StringComparison.OrdinalIgnoreCase)
                && !rel.SourceName.Contains("Releases", StringComparison.OrdinalIgnoreCase))
            {
                return GameIndex.Title(rel.SourceName);
            }

            if(rel.SourceName is "Romslab Switch" or "NXbrew" or "Ziperto")
                return GameIndex.Title(Regex.Replace(rel.Title,@"(?i)\s+(?:\(?(?:Nintendo )?Switch\s+)?(?:NSP|XCI|Free Download)\b.*$","").Trim());

            // Strip trailing version / recomp noise from custom RSS/JSON feed titles
            string cleaned = Regex.Replace(rel.Title, @"\s*[-–—]?\s*\bv?\d+(\.\d+){1,3}(?:[-_a-z0-9]*)?\b\s*$", "", RegexOptions.IgnoreCase).Trim();
            cleaned = Regex.Replace(cleaned, @"\s+[-–—]?\s*v\d{3,}\b.*$", "", RegexOptions.IgnoreCase);
            cleaned = CatalogSuffix.Replace(cleaned, "").TrimEnd(' ', ',', ':', '-', '–', '—');
            return GameIndex.Title(cleaned.Length > 0 ? cleaned : rel.Title);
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

                    // x64 alone is not a platform. A release can ship several operating
                    // systems, updater tools, and a map editor alongside the playable build.
                    static int WindowsZip(string name)
                    {
                        string n = name.ToLowerInvariant();
                        if (!n.EndsWith(".zip", StringComparison.Ordinal) ||
                            Regex.IsMatch(n, @"(?:linux|flatpak|appimage|macos|darwin|android|aarch64|arm64|updater|mapeditor|moddev|(?:^|[-_. ])(?:mac|osx|ios|src|source|symbols|pdb|debug|switch|icons|sdk)(?:[-_. ]|$))"))
                            return -1;
                        if (Regex.IsMatch(n, @"(?:^|[-_. ])(?:windows|win64|win|pc)(?:[-_. ]|$)")) return 3;
                        if (n.Contains("win64") || n.Contains("windows")) return 2;
                        return n.Contains("x64") ? 1 : 0;
                    }
                    var chosen = assets.Select(a => (Asset: a, Score: WindowsZip(a.Name)))
                        .Where(x => x.Score >= 0 && IsSafeHttpUrl(x.Asset.Url, allowLoopbackHttp: true))
                        .OrderByDescending(x => x.Score).Select(x => x.Asset).FirstOrDefault();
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
                if (sourceUrl=="https://dodi-repacks.site/"){
                    title=WebUtility.HtmlDecode(title);
                    if(!Regex.IsMatch(title,@"^\d+\s*[-\u2013\u2014]"))continue;
                    title=Regex.Replace(title,@"^\d+\s*[-\u2013\u2014]\s*","");
                }
                if(sourceUrl is "https://romslab.com/category/switch-games-1/" or "https://nxbrew.net/" or "https://www.ziperto.com/home/")
                    title=WebUtility.HtmlDecode(title);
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
            var itemsProp = doc.RootElement;
            // Hydra source indexes use downloads/uris instead of JSON Feed items/id.
            if (itemsProp.ValueKind == JsonValueKind.Object && itemsProp.TryGetProperty("downloads", out var downloads)
                && downloads.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in downloads.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("title", out var titleValue)
                        || titleValue.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(titleValue.GetString())
                        || !entry.TryGetProperty("uris", out var uris) || uris.ValueKind != JsonValueKind.Array) continue;
                    string? link = uris.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
                        .Select(v => v.GetString()).FirstOrDefault(IsSafeHttpsUrl);
                    if (link == null) continue;
                    string title = titleValue.GetString()!.Trim();
                    string? published = entry.TryGetProperty("uploadDate", out var date) && date.ValueKind == JsonValueKind.String ? date.GetString() : null;
                    result.Add(new CatalogReleaseInput { SourcePostId = link, Title = title,
                        TitleKey = NormalizeTitleKey(title), SourceUrl = link, DownloadUrl = link,
                        PublishedAt = published, ModifiedAt = published, Version = ExtractVersionFromTitle(title), RawJson = entry.GetRawText() });
                }
                return result;
            }
            if (itemsProp.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("items", out itemsProp))
                return result;
            if (itemsProp.ValueKind != JsonValueKind.Array) return result;

            foreach (var item in itemsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idProp)) continue;
                string postId = idProp.ValueKind == JsonValueKind.Number ? idProp.GetRawText() :
                    idProp.ValueKind == JsonValueKind.String ? idProp.GetString()?.Trim() ?? "" : "";
                if (postId.Length == 0) continue;

                string title = item.TryGetProperty("title", out var tProp) && tProp.ValueKind == JsonValueKind.String
                    ? tProp.GetString()?.Trim() ?? "Untitled Entry" : "Untitled Entry";
                string url = item.TryGetProperty("link", out var linkProp) && linkProp.ValueKind == JsonValueKind.String
                    ? linkProp.GetString()?.Trim() ?? sourceUrl
                    : item.TryGetProperty("url", out var uProp) && uProp.ValueKind == JsonValueKind.String
                        ? uProp.GetString()?.Trim() ?? sourceUrl : sourceUrl;
                string? pub = item.TryGetProperty("date_published", out var pProp) ? pProp.GetString() : null;
                string? mod = item.TryGetProperty("date_modified", out var mProp) ? mProp.GetString() : null;
                string? ver = item.TryGetProperty("version", out var vProp) && vProp.ValueKind == JsonValueKind.String
                    ? vProp.GetString() : ExtractVersionFromTitle(title);
                if (string.IsNullOrWhiteSpace(ver) && item.TryGetProperty("size", out var sizeProp))
                    ver = sizeProp.ValueKind == JsonValueKind.String ? sizeProp.GetString() : sizeProp.ValueKind == JsonValueKind.Number ? sizeProp.GetRawText() : null;
                string? Image(string field) => item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                    && IsSafeHttpUrl(value.GetString(), true) ? value.GetString() : null;
                string? img = Image("image") ?? Image("banner_image") ?? Image("thumbnail");

                string? downloadUrl = item.TryGetProperty("download_url", out var direct) &&
                    direct.ValueKind == JsonValueKind.String && IsSafeHttpsUrl(direct.GetString()) ? direct.GetString() : null;
                if (downloadUrl == null && item.TryGetProperty("attachments", out var attProp) && attProp.ValueKind == JsonValueKind.Array)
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
                if (downloadUrl == null && IsArchiveLink(safeUrl)) downloadUrl = safeUrl;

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
