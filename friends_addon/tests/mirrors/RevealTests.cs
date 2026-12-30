using OpenSmash.FriendsCore;
using Xunit;

public class RevealTests
{
    [Fact]
    public void TransitionAndSecondUseExpire()
    {
        var session = new RevealSession();
        session.OnTunnelTransition();
        Assert.Equal("Expired", session.Finish("observation"));
        var fresh = new RevealSession();
        Assert.Equal("observation", fresh.Finish("observation"));
        Assert.Equal("Expired", fresh.Finish("observation"));
    }

    [Fact]
    public void OnlyPublicSlugsMatchTheConfiguredDiagnostic()
    {
        var profile = GatewayListing.Load();
        Assert.Equal(250, profile.RevealFor(new("https://zovo.to/sample"))!.PollMs);
        Assert.Null(profile.RevealFor(new("https://zovo.to/go/sample")));
        Assert.Null(profile.RevealFor(new("https://zovo.to.example.org/sample")));
        Assert.Null(profile.RevealFor(new("https://name@zovo.to/sample")));
        Assert.Null(profile.RevealFor(new("http://zovo.to/sample")));
        Assert.Null(profile.RevealFor(new("https://zovo.to/sample?key=value")));
        Assert.Empty(profile.ExtractCandidates("https://zovo.to/sample"));
    }
}
