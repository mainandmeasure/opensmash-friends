using OpenSmash.FriendsCore;
using Xunit;

public sealed class GatewayListingTests
{
    static Uri Part(int ordinal, string host = "filekeeper.net", string basename = "sample") =>
        new($"https://{host}/id-{basename}-{ordinal}/{basename}.part{ordinal:00}.rar");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShuffledFivePartsUnpackInFilenameOrder(bool combine)
    {
        var urls = new[] { 3, 1, 5, 2, 4 }.Select(n =>
        {
            string host = combine && n == 2 ? "datanodes.to" : "filekeeper.net";
            return new Uri($"https://{host}/x/demo.part{n:00}.zip");
        });
        var plans = GatewayListing.Load().GroupNamedCandidates(urls);
        var plan = combine ? plans[0].Combine(new("Demo v1.0"), plans[1], new("Demo v1.0"))! : Assert.Single(plans);
        plan.CheckCoverage(unpack: true);
        var parts = plan.Files.Select(f => f.Part).ToArray();
        plan.ValidateSelection(parts);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, parts.Select(p => p.Number));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var data = new byte[65536];
            new Random(32).NextBytes(data);
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
            using (var file = zip.CreateEntry("payload.bin").Open()) file.Write(data);
            var chunks = stream.ToArray().Chunk(((int)stream.Length + 4) / 5).ToArray();
            using var db = new CatalogDb(Path.Combine(dir.FullName, "qa.db"));
            var output = await CatalogSync.DownloadPartsAsync(db, "shuffled", "Shuffled", "", parts, true, dir.FullName,
                confirm: (part, target, ct, _) => File.WriteAllBytesAsync(target, chunks[part.Number - 1], ct),
                batchConfirmed: true, listing: plan);
            var status = Assert.Single(db.ListDownloadHistory()).Status;
            Assert.Contains(combine ? "filekeeper.net + datanodes.to" : "Coverage provider-local", status);
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, "payload.bin")));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public void UnionRequiresIndependentIdentityAndExplicitChoice()
    {
        var plans = GatewayListing.Load().GroupNamedCandidates([Part(1), Part(3), Part(2, "datanodes.to")]);
        var local = plans[0];
        var peer = plans[1];
        Assert.Null(local.Combine(new("Game v1.0", 500), peer, new("Game v2.0", 500)));
        Assert.Null(local.Combine(new("Game v1.0", 500), peer, new("Game v1.0", 501)));
        Assert.Null(local.Combine(new("Game"), peer, new("Game")));
        Assert.Null(local.Combine(new("Game v1.0"), peer, new("Game")));
        var combined = local.Combine(new("Game v1.0", 500), peer, new("Game v1.0", 500))!;
        Assert.Equal(new[] { "basename", "version", "totalBytes" }, combined.MatchedFields);
        combined.CheckCoverage(true);
        Assert.Equal(new[] { 2 }, local.MissingOrdinals());
        Assert.Equal("Coverage provider-local", local.CoverageWarning);
    }

    [Fact]
    public void OnlyANamedMissingVolumeInTheSameArchivePinsRecovery()
    {
        var first = ArchivePart.Parse(Part(1));
        Assert.Equal(4, ArchiveReader.MissingVolume("Missing volume sample.part04.rar", first));
        Assert.Null(ArchiveReader.MissingVolume("Missing other.part04.rar", first));
        Assert.Null(ArchiveReader.MissingVolume("Damaged sample.part04.rar", first));
        Assert.Null(ArchiveReader.MissingVolume("Missing volume", first));
    }

    [Fact]
    public void ExtractsOnlyConfiguredPublicProviderCandidatesAndDeduplicates()
    {
        var profile = GatewayListing.Load();
        var text = $"""
            {Part(1)}
            {Part(1)}
            {Part(2, "datanodes.to")}
            https://filekeeper.net/
            https://filekeeper.net.example.org/not-a-provider
            https://datanodes.to@example.org/archive.rar
            https://fuckingfast.co/someopaqueid
            """;
        var urls = profile.ExtractCandidates(text);
        Assert.Equal(new[] { "filekeeper.net", "datanodes.to", "fuckingfast.co" }, urls.Select(u => u.Host));
        Assert.Equal(2, profile.GroupNamedCandidates(urls).Count);
    }

    [Fact]
    public void SortsByOrdinalAndReportsEveryKnownGapIncludingTrailingParts()
    {
        var plan = Assert.Single(GatewayListing.Load().GroupNamedCandidates([Part(4), Part(1), Part(2)], expectedCount: 7));
        Assert.Equal(new[] { 1, 2, 4 }, plan.Files.Select(f => f.Part.Number));
        Assert.Equal(new[] { 3, 5, 6, 7 }, plan.MissingOrdinals());
        Assert.Contains("3, 5, 6, 7", Assert.Throws<InvalidDataException>(() => plan.CheckCoverage(unpack: true)).Message);
    }

    [Fact]
    public void RepeatedFilesKeepOnlyDistinctAlternatesAndDoNotCreateAGap()
    {
        var primary = Part(1);
        var alternate = new Uri(primary.AbsoluteUri + "?route=alternate");
        var plan = Assert.Single(GatewayListing.Load().GroupNamedCandidates([primary, Part(2), primary, alternate], expectedCount: 2));
        plan.CheckCoverage(unpack: true);
        Assert.Equal(alternate, Assert.Single(plan.Files[0].Alternates));
        Assert.Empty(plan.Files[1].Alternates);
    }

    [Fact]
    public void SeparateHostersAndArchiveBasenamesDoNotMerge()
    {
        var plans = GatewayListing.Load().GroupNamedCandidates([
            Part(1), Part(1, "datanodes.to"), Part(1, basename: "extras")
        ]);
        Assert.Equal(3, plans.Count);
        foreach (var plan in plans) Assert.Equal(1, Assert.Single(plan.Files).Part.Number);
    }

    [Fact]
    public void AListingCannotProveItsOwnTrailingCoverage()
    {
        var plan = Assert.Single(GatewayListing.Load().GroupNamedCandidates([Part(1), Part(2)]));
        plan.CheckCoverage(unpack: false);
        plan.CheckCoverage(unpack: true);
        Assert.Equal("Coverage provider-local", plan.CoverageWarning);
    }
}
