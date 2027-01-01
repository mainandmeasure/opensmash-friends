using System.Net;
using OpenSmash.FriendsCore;
using Xunit;

namespace RegressionTests;

public sealed class CatalogSourceLinkTests
{
    [Theory]
    [InlineData("https://nxbrew.net", "rss", "https://nxbrew.net/feed/")]
    [InlineData("https://romslab.com", "rss", "https://romslab.com/category/switch-games-1/feed/")]
    [InlineData("https://www.ziperto.com/home/", "rss", "https://www.ziperto.com/feed/")]
    [InlineData("https://romslab.com/feed/?category=123", "rss", "https://romslab.com/feed/?category=123")]
    [InlineData("https://steamcommunity.com/linkfilter/?u=https%3A%2F%2Fexample.org%2Ffeed.json", "json_feed", "https://example.org/feed.json")]
    public async Task ResolvesEndpointBeforeFetching(string input, string kind, string expected)
    {
        var previous = FeedFetcher.TestTransport;
        try
        {
            string? requested = null;
            FeedFetcher.TestTransport = (uri, _, _) =>
            {
                requested = uri.AbsoluteUri;
                return Task.FromResult((HttpStatusCode.OK, kind == "rss" ? "<rss><channel/></rss>" : "{\"items\":[]}", (string?)null, (TimeSpan?)null));
            };
            await FeedFetcher.FetchSourceAsync(input, kind, null, default);
            Assert.Equal(expected, requested);
        }
        finally { FeedFetcher.TestTransport = previous; }
    }

    [Fact]
    public async Task LegacySteamRipWrapperParsesHydraIndex()
    {
        var previous = FeedFetcher.TestTransport;
        try
        {
            FeedFetcher.TestTransport = (uri, _, _) =>
            {
                Assert.Equal("hydralinks.cloud", uri.Host);
                Assert.Equal("/sources/steamrip.json", uri.AbsolutePath);
                return Task.FromResult((HttpStatusCode.OK, """{"downloads":[{"title":"Sample","uris":["file:///unsafe","https://example.org/sample.zip"],"uploadDate":"2026-12-31T00:00:00Z"},{"title":"Invalid","uris":["javascript:alert(1)"]}]}""", (string?)null, (TimeSpan?)null));
            };
            var result = await FeedFetcher.FetchSourceAsync("https://steamcommunity.com/linkfilter/?u=https%3A%2F%2Fhydralinks.cloud%2Fsources%2Fsteamrip.json", "json_feed", null, default);
            Assert.Equal("Sample", Assert.Single(result.Items).Title);
            Assert.Equal("https://example.org/sample.zip", result.Items[0].DownloadUrl);
        }
        finally { FeedFetcher.TestTransport = previous; }
    }

    [Theory]
    [InlineData("http://example.org/feed")]
    [InlineData("file:///C:/secret")]
    [InlineData("https://user:pass@example.org/feed")]
    public async Task RejectsUnsafeWrappedTargets(string target)
    {
        await Assert.ThrowsAsync<FormatException>(() => FeedFetcher.FetchSourceAsync(
            "https://steamcommunity.com/linkfilter/?u=" + Uri.EscapeDataString(target), "json_feed", null, default));
    }
}
