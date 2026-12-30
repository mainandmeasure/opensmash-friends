using OpenSmash.FriendsCore;
using Xunit;

public sealed class TransferQaTests : IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);
    static Uri FileUri(string file) => new("https://filekeeper.net/test/" + file);

    [Theory]
    [InlineData("https://localhost/a.zip")]
    [InlineData("https://example.org:8888/a.zip")]
    [InlineData("https://person@example.org/a.zip")]
    [InlineData("https://ad-maven.com/a.zip")]
    [InlineData("https://www.filecrypt.cc/a.zip")]
    [InlineData("https://www.up-4ever.net/a.zip")]
    [InlineData("https://zovo.to/a.zip")]
    public void TerminalValidationMatchesPicker(string url)
    {
        Assert.False(FeedFetcher.IsSafeDownloadUrl(url));
        Assert.False(FeedFetcher.IsArchiveLink(url));
    }

    [Theory]
    [InlineData("CON.zip")]
    [InlineData("LPT1.7z.001")]
    [InlineData("demo%2Fhidden.rar")]
    public void RejectsInvalidWindowsNames(string name) =>
        Assert.Throws<InvalidDataException>(() => ArchivePart.Parse(FileUri(name)));

    [Fact]
    public void LegacyAndSplitConventionsDoNotSupplyOneAnothersFirstVolume()
    {
        var profile = GatewayListing.Load();
        var plans = profile.GroupNamedCandidates(new[] { "a.rar", "a.r00", "a.r01", "a.rar.001", "a.rar.002", "b.7z", "b.7z.002" }.Select(FileUri));
        Assert.Equal(4, plans.Count);
        Assert.Equal(new[] { 1, 2, 3 }, plans[0].Files.Select(f => f.Part.Number));
        Assert.Equal(new[] { 1, 2 }, plans[1].Files.Select(f => f.Part.Number));
        Assert.Equal(new[] { 1 }, plans[3].MissingOrdinals());
        Assert.Equal(2, ArchiveReader.MissingVolume("Missing a.r00", plans[0].Files[0].Part));
        Assert.Equal(3, ArchiveReader.MissingVolume("Missing a.rar.003", plans[1].Files[0].Part));
    }

    [Fact]
    public void MissingThirdCannotBeReplacedByDuplicate()
    {
        var plan=Assert.Single(GatewayListing.Load().GroupNamedCandidates(
            new[]{1,2,2,4,5}.Select(i=>FileUri($"x.part{i}.zip")),5));
        Assert.Equal(new[]{3},plan.MissingOrdinals());
        Assert.Contains("part 3",Assert.Throws<InvalidDataException>(()=>plan.CheckCoverage(true)).Message);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("sha")]
    [InlineData("title")]
    public void NewReleaseRejectsLateDiscoveryEvenWithUnchangedTimestamp(string change)
    {
        using var db=new CatalogDb(Path.Combine(dir.FullName,"qa.db"),true);
        var s=db.AddSource("QA","https://example.org/feed","json_feed");
        var item=new CatalogReleaseInput {SourcePostId="a",Title="Sample",TitleKey="sample",SourceUrl="https://example.org/page"};
        db.UpsertGameRelease(s.Id,item);
        var old=Assert.Single(db.ListCatalog());
        var now=DateTimeOffset.UtcNow;
        db.StoreDiscoveredMirrors(old,[FileUri("a.zip")],now);
        Assert.Single(db.ReadDiscoveredMirrors(old.Id,now));
        if(change=="version")item.Version="2.0";
        if(change=="sha")item.Sha256=new string('a',64);
        if(change=="title")item.Title="Different";
        db.UpsertGameRelease(s.Id,item);
        Assert.Empty(db.ReadDiscoveredMirrors(old.Id,now));
        db.StoreDiscoveredMirrors(old,[FileUri("a.zip")],now.AddSeconds(1));
        Assert.Empty(db.ReadDiscoveredMirrors(old.Id,now.AddSeconds(2)));
    }

    [Fact]
    public async Task ResumeRevalidatesDigestAfterSameLengthChange()
    {
        var part=ArchivePart.Parse(FileUri("demo.zip"));
        byte[] bytes=[1,2,3,4,5,6];
        var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        Task<string> Run()=>CatalogSync.DownloadPartsAsync(null,"qa","Demo","",[part],false,dir.FullName,digest,
            confirm:(_,target,ct,_)=>File.WriteAllBytesAsync(target,bytes,ct),batchConfirmed:true);
        var path=Path.Combine(await Run(),part.Name);
        using(var file=File.OpenWrite(path))file.WriteByte(9);
        await Assert.ThrowsAsync<InvalidDataException>(Run);
    }

    [Fact]
    public async Task InterruptedOrFullDiskNeverPublishesPartialUnpack()
    {
        var part=ArchivePart.Parse(FileUri("demo.zip"));
        foreach(bool full in new[]{false,true})
        {
            await Assert.ThrowsAsync<IOException>(()=>CatalogSync.DownloadPartsAsync(null,"qa","Demo","",[part],true,dir.FullName,
                confirm:(_,target,ct,_)=>{File.WriteAllBytes(target,[1,2,3]);throw new IOException(full?"disk full":"interrupted",full?unchecked((int)0x80070070):unchecked((int)0x80070040));},batchConfirmed:true));
            Assert.Empty(dir.GetFiles("*",SearchOption.AllDirectories));
            Assert.Empty(dir.GetDirectories("Unpacked*",SearchOption.AllDirectories));
        }
    }

    [Fact]
    public void FailedReplacementRollsBackOriginalMirrors()
    {
        using var db=new CatalogDb(Path.Combine(dir.FullName,"rollback.db"),true);
        var src=db.AddSource("QA","https://example.org/feed","json_feed");
        db.UpsertGameRelease(src.Id,new CatalogReleaseInput {SourcePostId="a",Title="Sample",TitleKey="sample",SourceUrl="https://example.org/page"});
        var row=Assert.Single(db.ListCatalog());
        var now=DateTimeOffset.UtcNow;
        db.StoreDiscoveredMirrors(row,[FileUri("original.zip")],now);
        typeof(CatalogDb).GetMethod("Exec",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(db,["CREATE TRIGGER qa_fail BEFORE INSERT ON mirrors WHEN new.ordinal=2 BEGIN SELECT RAISE(ABORT,'qa'); END;"]);
        Assert.Throws<InvalidOperationException>(()=>db.StoreDiscoveredMirrors(row,[FileUri("a.zip"),FileUri("b.zip")],now.AddSeconds(1)));
        Assert.Equal(FileUri("original.zip"),Assert.Single(db.ReadDiscoveredMirrors(row.Id,now.AddSeconds(2))));
        Assert.Empty(db.ReadDiscoveredMirrors(row.Id,now.AddMinutes(30)));
    }

    [Fact]
    public async Task ConcurrentRefreshThenCancellationPreservesTheCatalog()
    {
        using var db=new CatalogDb(Path.Combine(dir.FullName,"concurrent.db"),true);
        var src=db.AddSource("QA","https://example.org/feed","json_feed");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var part=ArchivePart.Parse(FileUri("sample.zip"));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var task=CatalogSync.DownloadPartsAsync(db,"qa-cancel","Sample","",[part],true,dir.FullName,ct:deadline.Token,
            confirm:async (_,path,ct,_)=>{
                await File.WriteAllBytesAsync(path,[1,2,3],ct);
                entered.SetResult();
                await Task.Delay(Timeout.Infinite,ct);
            },batchConfirmed:true);
        await entered.Task.WaitAsync(deadline.Token);
        db.CommitFeedSync(src.Id,[new CatalogReleaseInput {SourcePostId="a",Title="New Game",TitleKey="new",SourceUrl="https://example.org/new"}],null,null);
        CatalogSync.CancelDownload("qa-cancel");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>task);
        Assert.Equal("New Game",Assert.Single(db.ListCatalog()).Title);
        Assert.Empty(db.ListDownloadHistory());
        Assert.Null(CatalogSync.ProgressOf("qa-cancel"));
        Assert.Empty(dir.GetFiles("*.partial",SearchOption.AllDirectories));
        Assert.Empty(dir.GetDirectories("Unpacked*",SearchOption.AllDirectories));
    }


    [Fact]
    public void ArtworkRefreshPreservesLocalChoiceAndDoesNotReuseArtForDifferentTitle()
    {
        using var db=CatalogDb.OpenMemory();
        var source=db.AddSource("QA","https://example.org/feed","json_feed");
        var item=new CatalogReleaseInput {SourcePostId="a",Title="First",TitleKey="first",SourceUrl="https://example.org/a",CoverUrl="https://example.org/one.png"};
        db.UpsertGameRelease(source.Id,item);
        item.CoverUrl="https://example.org/two.png";
        Assert.Equal(1,db.UpsertGameRelease(source.Id,item));
        Assert.Equal(item.CoverUrl,Assert.Single(db.ListCatalog()).CoverUrl);
        string custom=Path.Combine(dir.FullName,"custom.png");
        db.UpdateCoverPathByTitleKey("first",custom);
        item.Version="2";
        db.UpsertGameRelease(source.Id,item);
        Assert.Equal(custom,Assert.Single(db.ListCatalog()).CoverUrl);
        item.Title="Second";item.TitleKey="second";item.CoverUrl=null;
        db.UpsertGameRelease(source.Id,item);
        Assert.Null(Assert.Single(db.ListCatalog()).CoverUrl);
    }
}
