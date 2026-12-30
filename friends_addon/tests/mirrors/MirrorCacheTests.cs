using OpenSmash.FriendsCore;
using Xunit;

public sealed class MirrorCacheTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "lumina-mirrors-" + Guid.NewGuid().ToString("N"));
    string DbPath => Path.Combine(_folder, "catalog.sqlite3");
    static readonly Uri[] Volumes = [
        new("https://files.example.org/game.part03.rar"),
        new("https://files.example.org/game.part01.rar"),
        new("https://files.example.org/game.part02.rar"),
        new("https://files.example.org/extras.zip")
    ];

    static (CustomSourceRow Source, CatalogReleaseInput Input, CatalogReleaseRow Release) AddRelease(CatalogDb db)
    {
        var source = db.AddSource("Fixture", "https://catalog.example.org/index.json", "json_feed");
        var input = new CatalogReleaseInput
        {
            SourcePostId = "1",
            SourceUrl = "https://catalog.example.org/games/demo",
            Title = "Demo",
            TitleKey = "demo"
        };
        db.UpsertGameRelease(source.Id, input);
        return (source, input, Assert.Single(db.ListCatalog()));
    }

    [Fact]
    public void DisabledByDefaultAndMigratesExistingCatalog()
    {
        var now = DateTimeOffset.UtcNow;
        long id;
        using (var original = new CatalogDb(DbPath))
        {
            var release = AddRelease(original).Release;
            id = release.Id;
            original.StoreDiscoveredMirrors(release, Volumes, now);
            Assert.Empty(original.ReadDiscoveredMirrors(id, now));
        }
        using var migrated = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        Assert.Equal(id, Assert.Single(migrated.ListCatalog()).Id);
        Assert.Empty(migrated.ReadDiscoveredMirrors(id, now));
    }

    [Fact]
    public void RestartsPreserveSourceOrderAndLetArchiveReaderGroupFiles()
    {
        var now = DateTimeOffset.UtcNow;
        long id;
        using (var db = new CatalogDb(DbPath, mirrorCacheEnabled: true))
        {
            var release = AddRelease(db).Release;
            id = release.Id;
            db.StoreDiscoveredMirrors(release, Volumes.Append(Volumes[0]), now);
        }
        using var reopened = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        var urls = reopened.ReadDiscoveredMirrors(id, now.AddMinutes(29));
        Assert.Equal(Volumes, urls);
        var groups = ArchivePart.Group(urls);
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { 1, 2, 3 }, groups[0].Select(part => part.Number));
        Assert.Equal("extras.zip", Assert.Single(groups[1]).Name);
        Assert.Empty(reopened.ReadDiscoveredMirrors(id, now.AddMinutes(30)));
    }

    [Fact]
    public void FailureRequiresDiscoveryAndSuccessfulRefreshRestoresTheWholeSet()
    {
        using var db = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        var release = AddRelease(db).Release;
        var now = DateTimeOffset.UtcNow;
        db.StoreDiscoveredMirrors(release, Volumes, now);
        db.MarkMirrorFailed(release.Id, Volumes[0]);
        db.StoreDiscoveredMirrors(release, Array.Empty<Uri>(), now.AddMinutes(1));
        Assert.Empty(db.ReadDiscoveredMirrors(release.Id, now.AddMinutes(1)));
        db.StoreDiscoveredMirrors(release, Volumes, now.AddMinutes(1));
        Assert.Equal(Volumes, db.ReadDiscoveredMirrors(release.Id, now.AddMinutes(2)));
    }

    [Fact]
    public void OldDiscoveryCannotReplaceNewerDiscoveryOrRepopulateAnUpdatedRelease()
    {
        using var db = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        var (source, input, release) = AddRelease(db);
        var now = DateTimeOffset.UtcNow;
        db.StoreDiscoveredMirrors(release, Volumes, now);
        db.StoreDiscoveredMirrors(release, [Volumes[3]], now.AddSeconds(-1));
        Assert.Equal(Volumes, db.ReadDiscoveredMirrors(release.Id, now));
        input.SourceUrl += "/updated";
        db.UpsertGameRelease(source.Id, input);
        db.StoreDiscoveredMirrors(release, Volumes, now.AddSeconds(1));
        Assert.Empty(db.ReadDiscoveredMirrors(release.Id, now.AddSeconds(2)));
    }

    [Fact]
    public void StartupRemovesExpiredRowsAndSourceDeleteCascades()
    {
        long id;
        long sourceId;
        var old = DateTimeOffset.UtcNow.AddMinutes(-31);
        using (var db = new CatalogDb(DbPath, mirrorCacheEnabled: true))
        {
            var (source, _, release) = AddRelease(db);
            (sourceId, id) = (source.Id, release.Id);
            db.StoreDiscoveredMirrors(release, Volumes, old);
            Assert.NotEmpty(db.ReadDiscoveredMirrors(id, old));
        }
        using var reopened = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        Assert.Empty(reopened.ReadDiscoveredMirrors(id, old));
        var now = DateTimeOffset.UtcNow;
        reopened.StoreDiscoveredMirrors(Assert.Single(reopened.ListCatalog()), Volumes, now);
        reopened.DeleteSource(sourceId);
        Assert.Empty(reopened.ReadDiscoveredMirrors(id, now));
    }

    [Fact]
    public async Task ChallengedFeedKeepsItsCachedEntriesAndOtherFeedsStillSync()
    {
        using var db = CatalogDb.OpenMemory();
        var (source, _, original) = AddRelease(db);
        var other = db.AddSource("Second feed", "https://other.example.org/index.json", "json_feed");
        var incoming = new CatalogReleaseInput
        {
            SourcePostId = "2", SourceUrl = other.Url, Title = "Second Game", TitleKey = "second-game"
        };
        var result = await CatalogSync.SyncAllAsync(db, browserFeed: (row, _) => row.Id == source.Id
            ? Task.FromException<FeedFetchOutcome>(new InvalidOperationException("Challenged: HTTP 403"))
            : Task.FromResult(new FeedFetchOutcome(false, [incoming], null, null)));
        Assert.Contains("HTTP 403", Assert.Single(result.Errors));
        Assert.Contains(db.ListCatalog(), entry => entry.Id == original.Id);
        Assert.Contains(db.ListCatalog(), entry => entry.SourceId == other.Id);
    }

    [Fact]
    public void DiagnosticNumbersMigrateAndNeverProvideCoverage()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var scalar = typeof(CatalogDb).GetMethod("QueryScalarLong", flags)!;
        var exec = typeof(CatalogDb).GetMethod("Exec", flags)!;
        var now = DateTimeOffset.UtcNow;
        long id;
        using (var db = new CatalogDb(DbPath, mirrorCacheEnabled: true))
        {
            var release = AddRelease(db).Release;
            id = release.Id;
            db.StoreDiscoveredMirrors(release, [Volumes[0], Volumes[1], Volumes[3]], now);
            Assert.Equal(3L, scalar.Invoke(db, ["SELECT part_number FROM mirrors WHERE ordinal=1"]));
            Assert.Equal(1L, scalar.Invoke(db, ["SELECT COUNT(*) FROM mirrors WHERE part_number IS NULL"]));
            exec.Invoke(db, ["ALTER TABLE mirrors DROP COLUMN part_number"]);
        }
        using var migrated = new CatalogDb(DbPath, mirrorCacheEnabled: true);
        Assert.Equal(3L, scalar.Invoke(migrated, ["SELECT COUNT(*) FROM mirrors WHERE part_number IS NULL"]));
        var groups = ArchivePart.Group(migrated.ReadDiscoveredMirrors(id, now));
        var archive = groups.Single(g => g[0].Number > 0);
        Assert.Contains("part 2", Assert.Throws<InvalidDataException>(() => ArchivePart.Validate(archive)).Message);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var file in new[] { DbPath, DbPath + "-wal", DbPath + "-shm" }) File.Delete(file);
        Directory.Delete(_folder);
    }
}
