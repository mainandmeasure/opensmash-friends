// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore;

public sealed record ListingOrdinal(ArchivePart Part, IReadOnlyList<Uri> Alternates);

public sealed record ListingIdentity(string Title, long? TotalBytes = null)
{
    static readonly Regex Token = new(@"(?i)(?<![a-z0-9])(?:v\d+|\d+\.\d+)(?:\.\d+)*(?:[a-z]+\d*)?(?:-[a-z]+\d*)?(?![a-z0-9])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public string? Version
    {
        get
        {
            var match = Token.Match(Title);
            return match.Success ? match.Value : null;
        }
    }
}

public sealed record ListingPlan(IReadOnlyList<ListingOrdinal> Files, int? ExpectedCount)
{
    public string? CoverageWarning => Files.Count > 0 && Files[0].Part.Number > 0 && ExpectedCount == null && MatchedFields.Count == 0
        ? "Coverage provider-local" : null;
    public IReadOnlyList<string> MatchedFields { get; private init; } = Array.Empty<string>();
    public bool Combined => MatchedFields.Count > 0;

    // Offer a separate, explicit choice. Neither original provider is changed.
    public ListingPlan? Combine(ListingIdentity left, ListingPlan other, ListingIdentity right)
    {
        if (Combined || other.Combined || Files.Count == 0 || other.Files.Count == 0) return null;
        var first = Files[0].Part;
        var peer = other.Files[0].Part;
        if (first.Link.IdnHost == peer.Link.IdnHost || first.Number == 0 || peer.Number == 0 ||
            !first.Set.Equals(peer.Set, StringComparison.OrdinalIgnoreCase)) return null;
        var fields = new List<string> { "basename" };
        if (left.Version != null || right.Version != null)
        {
            if (!string.Equals(left.Version, right.Version, StringComparison.OrdinalIgnoreCase)) return null;
            fields.Add("version");
        }
        if (left.TotalBytes > 0 && right.TotalBytes > 0)
        {
            if (left.TotalBytes != right.TotalBytes) return null;
            fields.Add("totalBytes");
        }
        if (fields.Count == 1 || (ExpectedCount != null && other.ExpectedCount != null && ExpectedCount != other.ExpectedCount)) return null;
        var merged = Files.Concat(other.Files).DistinctBy(f => f.Part.Number).OrderBy(f => f.Part.Number).ToArray();
        if (merged.Length == Files.Count) return null;
        return new ListingPlan(merged, ExpectedCount ?? other.ExpectedCount) { MatchedFields = fields.ToArray() };
    }

    public void ValidateSelection(ArchivePart[] selection)
    {
        if (!Files.Select(f => f.Part).SequenceEqual(selection)) throw new InvalidDataException("Select the entire plan.");
        CheckCoverage(true);
    }

    public int[] MissingOrdinals()
    {
        var covered = Files.Select(f => f.Part.Number).Where(n => n > 0).ToHashSet();
        if (covered.Count == 0) return Array.Empty<int>();
        return Enumerable.Range(1, ExpectedCount ?? covered.Max()).Where(n => !covered.Contains(n)).ToArray();
    }

    public void CheckCoverage(bool unpack)
    {
        if (Files.Count == 0) throw new InvalidDataException("The provider returned no named files.");
        if (ExpectedCount is int count && Files.Any(f => f.Part.Number > count))
            throw new InvalidDataException("The provider returned a part number beyond the declared archive size.");
        var missing = MissingOrdinals();
        if (missing.Length > 0)
            throw new InvalidDataException($"Archive incomplete — no working link for part {string.Join(", ", missing)}. Pick another source.");
        if (unpack)
        {
            var first = Files[0].Part;
            if (Combined && Files.Any(f => !f.Part.Set.Equals(first.Set, StringComparison.OrdinalIgnoreCase) ||
                ArchivePart.Parse(f.Part.Link) != f.Part)) throw new InvalidDataException("Archive identity changed.");
            ArchivePart.Validate(Files.Select(f => f.Part).ToArray(), Combined);
        }
    }
}

public sealed class GatewayListing
{
    sealed record Extraction(string Mode, string LinkRegex);
    sealed record Profile(string SourceHost, string GatewayHost, Extraction Extract, string[] TerminalHosts, RevealProfile? Reveal = null);

    public sealed record RevealProfile(string Host, string Kind, string Mode, string[] Matchers, string[] RequireTextAny,
        int PollMs, int TimeoutMs, bool Countdown, bool Challenged);

    public RevealProfile? RevealFor(Uri uri)
    {
        if (_profile.Reveal is not { Kind: "gateway", Mode: "reveal", Countdown: false, Challenged: false,
            PollMs: >= 100 and <= 1000, TimeoutMs: >= 1000 and <= 20000,
            Matchers.Length: > 0, RequireTextAny.Length: > 0 } p) return null;
        return Safe(uri) && HostIs(uri, p.Host) && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
            Regex.IsMatch(uri.AbsolutePath, @"^/[a-zA-Z0-9_-]{1,128}$") ? p : null;
    }
    readonly Profile _profile;
    readonly Regex _links;
    readonly HashSet<string> _terminals;
    static readonly Regex Anchor = new(@"<a\b[^>]{0,4096}?\s+href\s*=\s*[""'](?<href>[^""'<>]{1,4096})[""'][^>]*>(?<label>[^<]{1,180})</a>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    GatewayListing(Profile profile)
    {
        _profile = profile;
        if (profile.Extract.Mode != "listing") throw new InvalidDataException("Unsupported gateway extraction mode.");
        _links = new Regex(profile.Extract.LinkRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        _terminals = new HashSet<string>(profile.TerminalHosts, StringComparer.OrdinalIgnoreCase);
    }

    public static bool Enabled => string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_GATEWAYS"),
        "on", StringComparison.OrdinalIgnoreCase);

    public static GatewayListing Load(string? overridePath = null)
    {
        using var stream = overridePath != null && File.Exists(overridePath) ? File.OpenRead(overridePath) :
            typeof(GatewayListing).Assembly.GetManifestResourceStream("Lumina.hosters.json")!;
        return new(JsonSerializer.Deserialize<Profile>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Missing gateway profile."));
    }

    static bool Safe(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && !uri.IsLoopback;

    public bool MatchesSource(Uri source) => Safe(source) && HostIs(source, _profile.SourceHost);
    public bool MatchesGateway(Uri gateway) => Safe(gateway) && HostIs(gateway, _profile.GatewayHost);
    static bool HostIs(Uri uri, string host) => uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase);

    internal IEnumerable<Uri> FindListingLinks(string html) =>
        Anchor.Matches(html).Select(match => (
                Label: WebUtility.HtmlDecode(match.Groups["label"].Value).Trim(),
                Url: Uri.TryCreate(WebUtility.HtmlDecode(match.Groups["href"].Value), UriKind.Absolute, out var uri) ? uri : null))
            .Where(a => a.Label.StartsWith("Filehoster:", StringComparison.OrdinalIgnoreCase) &&
                a.Url != null && MatchesGateway(a.Url))
            .Select(a => a.Url!).DistinctBy(uri => uri.AbsoluteUri);

    public IReadOnlyList<Uri> ExtractCandidates(string text) =>
        _links.Matches(text).Select(match => Uri.TryCreate(match.Value, UriKind.Absolute, out var url) ? url : null)
            .Where(uri => uri != null && Safe(uri) && _terminals.Contains(uri.IdnHost) && uri.AbsolutePath.Length > 1)
            .Select(uri => uri!).DistinctBy(uri => uri.AbsoluteUri).ToArray();

    public IReadOnlyList<ListingPlan> GroupNamedCandidates(IEnumerable<Uri> candidates, int? expectedCount = null)
    {
        if (expectedCount is < 1 or > 99999) throw new ArgumentOutOfRangeException(nameof(expectedCount));
        var named = new List<ArchivePart>();
        foreach (var uri in candidates.DistinctBy(uri => uri.AbsoluteUri))
        {
            if (!Safe(uri) || !_terminals.Contains(uri.IdnHost) || !FeedFetcher.IsArchiveLink(uri.AbsoluteUri)) continue;
            try { named.Add(ArchivePart.Parse(uri)); }
            catch (InvalidDataException) { }
        }

        return named.GroupBy(p => (p.Link.IdnHost, p.Set.ToUpperInvariant())).Select(group =>
        {
            bool numbered = group.Any(p => p.Number > 0);
            int position = 0;
            foreach (var item in group.DistinctBy(p => p.Number))
            {
                position++;
                if (item.Number > 0 && item.Number != position)
                    System.Diagnostics.Trace.TraceWarning($"Archive part {item.Number} at discovery position {position} on {item.Link.IdnHost}.");
            }
            var files = group.GroupBy(p => numbered && p.Number == 0 ? 1 : p.Number)
                .OrderBy(parts => parts.Key)
                .Select(parts =>
                {
                    var primary = parts.First();
                    return new ListingOrdinal(primary with { Number = parts.Key },
                        parts.Skip(1).Where(p => p.Name.Equals(primary.Name, StringComparison.OrdinalIgnoreCase))
                            .Select(p => p.Link).ToArray());
                }).ToArray();
            return new ListingPlan(files, numbered ? expectedCount : 1);
        }).ToArray();
    }
}
