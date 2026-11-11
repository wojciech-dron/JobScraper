using JobScraper.IntegrationTests.Host;
using JobScraper.Web.Common.Entities;
using JobScraper.Web.Modules.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobScraper.IntegrationTests.Features.CustomScrapers;

public class CustomScraperHistoryTests(BaseTestingFixture fixture, ITestOutputHelper outputHelper)
    : IntegrationTestBase(fixture, outputHelper)
{
    private IDbContextFactory<JobsDbContext> DbFactory =>
        Scope.ServiceProvider.GetRequiredService<IDbContextFactory<JobsDbContext>>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveThroughFactory_ShouldPersistCompleteInitialSnapshot(bool useAsync)
    {
        var config = NewConfig();
        var beforeSave = DateTime.UtcNow;
        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            db.CustomScraperConfigs.Add(config);
            if (useAsync)
                await db.SaveChangesAsync(CancellationToken);
            else
                db.SaveChanges();
        }

        await using var check = await DbFactory.CreateDbContextAsync(CancellationToken);
        var saved = await check.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
        var snapshot = await check.CustomScraperScriptHistories
            .SingleAsync(x => x.CustomScraperConfigId == config.Id, CancellationToken);

        snapshot.Id.ShouldBeGreaterThan(0);
        snapshot.CustomScraperConfigId.ShouldBe(saved.Id);
        snapshot.ListScraperScript.ShouldBe("original list");
        snapshot.DetailsScraperScript.ShouldBeNull();
        snapshot.PaginationScript.ShouldBe("");
        snapshot.DetailsScrapingEnabled.ShouldBeFalse();
        snapshot.CreatedAt.ShouldBeGreaterThanOrEqualTo(beforeSave);
        snapshot.CreatedAt.ShouldBeLessThanOrEqualTo(DateTime.UtcNow);
        saved.UpdatedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ScriptChangesAndRestore_ShouldKeepAllVersionsWithoutDuplicatingUnchangedState()
    {
        var config = NewConfig();
        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            db.CustomScraperConfigs.Add(config);
            await db.SaveChangesAsync(CancellationToken);
        }

        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            var saved = await db.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
            saved.ListScraperScript = "changed list";
            saved.DetailsScraperScript = "";
            saved.PaginationScript = null;
            saved.DetailsScrapingEnabled = true;
            await db.SaveChangesAsync(CancellationToken);
        }

        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            var saved = await db.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
            var original = await db.CustomScraperScriptHistories
                .Where(x => x.CustomScraperConfigId == config.Id)
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstAsync(CancellationToken);
            saved.ListScraperScript = original.ListScraperScript;
            saved.DetailsScraperScript = original.DetailsScraperScript;
            saved.PaginationScript = original.PaginationScript;
            saved.DetailsScrapingEnabled = original.DetailsScrapingEnabled;
            await db.SaveChangesAsync(CancellationToken);
            await db.SaveChangesAsync(CancellationToken);
        }

        await using var check = await DbFactory.CreateDbContextAsync(CancellationToken);
        var versions = await check.CustomScraperScriptHistories
            .Where(x => x.CustomScraperConfigId == config.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(CancellationToken);
        versions.Count.ShouldBe(3);
        versions.Select(x => x.ListScraperScript).ShouldBe(["original list", "changed list", "original list"]);
        versions.Select(x => x.DetailsScraperScript).ShouldBe(new string?[] { null, "", null });
        versions.Select(x => x.PaginationScript).ShouldBe(new string?[] { "", null, "" });
        versions.Select(x => x.DetailsScrapingEnabled).ShouldBe([false, true, false]);
        var restored = await check.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
        restored.ListScraperScript.ShouldBe("original list");
        restored.DetailsScraperScript.ShouldBeNull();
        restored.PaginationScript.ShouldBe("");
        restored.DetailsScrapingEnabled.ShouldBeFalse();
        restored.UpdatedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task MetadataChanges_ShouldPersistWithoutAddingScriptHistory()
    {
        var config = NewConfig();
        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            db.CustomScraperConfigs.Add(config);
            await db.SaveChangesAsync(CancellationToken);
        }

        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            var saved = await db.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
            saved.DataOrigin = "changed origin";
            saved.Domain = "changed.example";
            saved.TestListUrl = "https://changed.example/list";
            saved.TestDetailsUrl = "https://changed.example/details";
            await db.SaveChangesAsync(CancellationToken);
        }

        await using var check = await DbFactory.CreateDbContextAsync(CancellationToken);
        var result = await check.CustomScraperConfigs.SingleAsync(x => x.Id == config.Id, CancellationToken);
        result.DataOrigin.ShouldBe("changed origin");
        result.Domain.ShouldBe("changed.example");
        result.TestListUrl.ShouldBe("https://changed.example/list");
        result.TestDetailsUrl.ShouldBe("https://changed.example/details");
        (await check.CustomScraperScriptHistories.CountAsync(x => x.CustomScraperConfigId == config.Id,
            CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task DeleteWithoutLoadingHistory_ShouldCascadeOnlyForDeletedScraper()
    {
        var deleted = NewConfig();
        var retained = NewConfig();
        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            db.CustomScraperConfigs.AddRange(deleted, retained);
            await db.SaveChangesAsync(CancellationToken);
            deleted.ListScraperScript = "changed list";
            await db.SaveChangesAsync(CancellationToken);
            (await db.CustomScraperScriptHistories.CountAsync(x => x.CustomScraperConfigId == deleted.Id,
                CancellationToken)).ShouldBe(2);
        }

        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            var saved = await db.CustomScraperConfigs.SingleAsync(x => x.Id == deleted.Id, CancellationToken);
            db.ChangeTracker.Entries<CustomScraperScriptHistory>().ShouldBeEmpty();
            db.CustomScraperConfigs.Remove(saved);
            await db.SaveChangesAsync(CancellationToken);
        }

        await using var check = await DbFactory.CreateDbContextAsync(CancellationToken);
        (await check.CustomScraperConfigs.AnyAsync(x => x.Id == deleted.Id, CancellationToken)).ShouldBeFalse();
        (await check.CustomScraperScriptHistories.AnyAsync(x => x.CustomScraperConfigId == deleted.Id,
            CancellationToken)).ShouldBeFalse();
        (await check.CustomScraperConfigs.AnyAsync(x => x.Id == retained.Id, CancellationToken)).ShouldBeTrue();
        var remaining = await check.CustomScraperScriptHistories
            .SingleAsync(x => x.CustomScraperConfigId == retained.Id, CancellationToken);
        remaining.ListScraperScript.ShouldBe("original list");
    }

    [Fact]
    public async Task UpdatingOneScraper_ShouldNotChangeAnotherScrapersHistory()
    {
        var changed = NewConfig();
        var unchanged = NewConfig();
        long unchangedHistoryId;
        DateTime unchangedCreatedAt;
        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            db.CustomScraperConfigs.AddRange(changed, unchanged);
            await db.SaveChangesAsync(CancellationToken);
            var snapshot = await db.CustomScraperScriptHistories
                .SingleAsync(x => x.CustomScraperConfigId == unchanged.Id, CancellationToken);
            unchangedHistoryId = snapshot.Id;
            unchangedCreatedAt = snapshot.CreatedAt;
        }

        await using (var db = await DbFactory.CreateDbContextAsync(CancellationToken))
        {
            var saved = await db.CustomScraperConfigs.SingleAsync(x => x.Id == changed.Id, CancellationToken);
            saved.DetailsScrapingEnabled = true;
            await db.SaveChangesAsync(CancellationToken);
        }

        await using var check = await DbFactory.CreateDbContextAsync(CancellationToken);
        var versions = await check.CustomScraperScriptHistories
            .Where(x => x.CustomScraperConfigId == changed.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(CancellationToken);
        versions.Select(x => x.DetailsScrapingEnabled).ShouldBe([false, true]);
        var untouched = await check.CustomScraperScriptHistories
            .SingleAsync(x => x.CustomScraperConfigId == unchanged.Id, CancellationToken);
        untouched.Id.ShouldBe(unchangedHistoryId);
        untouched.CreatedAt.ShouldBe(unchangedCreatedAt);
        untouched.ListScraperScript.ShouldBe("original list");
        untouched.DetailsScraperScript.ShouldBeNull();
        untouched.PaginationScript.ShouldBe("");
        untouched.DetailsScrapingEnabled.ShouldBeFalse();
    }

    private static CustomScraperConfig NewConfig() => new()
    {
        DataOrigin = "test",
        Domain = "example.com",
        ListScraperScript = "original list",
        DetailsScraperScript = null,
        PaginationScript = "",
    };
}