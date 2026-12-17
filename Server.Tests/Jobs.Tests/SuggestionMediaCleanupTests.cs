namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Jobs.Pages;
using Server.Jobs.RegularlyScheduled;
using Server.Jobs.Suggestions;
using Server.Models;
using Server.Models.Pages;
using Server.Models.Suggestions;
using Shared.Utilities;
using Xunit;

public sealed class SuggestionMediaCleanupTests : IClassFixture<RealUnitTestDatabaseFixture>
{
    private readonly RealUnitTestDatabaseFixture fixture;

    public SuggestionMediaCleanupTests(RealUnitTestDatabaseFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task UsedImagesAreKeptAndOrphanedOnesDeleted()
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention().Options);

        var old = DateTime.UtcNow.AddDays(-5);
        var used = CreateFile("used", old);
        var orphan = CreateFile("orphan", old);
        var recent = CreateFile("recent", DateTime.UtcNow.AddHours(-1));
        var recentlyUnused = CreateFile("recently-unused", old);
        await database.MediaFiles.AddRangeAsync(used, orphan, recent, recentlyUnused);

        var suggestion = new Suggestion
        {
            Title = "Media usage test suggestion",
            Slug = "media-usage-test",
            RawMarkdown = $"![image]({MediaLinkParser.FormatDestination("png", used.GlobalId)}) and " +
                $"![second]({MediaLinkParser.FormatDestination("png", recentlyUnused.GlobalId)})",
        };
        await database.Suggestions.AddAsync(suggestion);
        await database.SaveChangesAsync();

        try
        {
            var usageJob = new UpdateSuggestionMediaUsageJob(NullLogger<UpdateSuggestionMediaUsageJob>.Instance,
                database);
            await usageJob.Execute(MediaFileUsage.UsageType.Suggestion, suggestion.Id, CancellationToken.None);

            Assert.Equal(2, await database.MediaFileUsages.CountAsync(u =>
                u.UsedByResource == suggestion.Id && u.Usage == MediaFileUsage.UsageType.Suggestion));

            // Remove the second image, which starts its unused time now
            await database.Suggestions.Where(s => s.Id == suggestion.Id).ExecuteUpdateAsync(update =>
                update.SetProperty(s => s.RawMarkdown,
                    $"![image]({MediaLinkParser.FormatDestination("png", used.GlobalId)})"));
            await usageJob.Execute(MediaFileUsage.UsageType.Suggestion, suggestion.Id, CancellationToken.None);

            var unusedSince = await database.MediaFiles.Where(f => f.Id == recentlyUnused.Id)
                .Select(f => f.UnusedSince).SingleAsync();
            Assert.NotNull(unusedSince);
            Assert.True(unusedSince > DateTime.UtcNow.AddMinutes(-5));

            var jobs = Substitute.For<IBackgroundJobClient>();
            await new DeleteOrphanedUserUploadsJob(database, jobs, NullLogger<DeleteOrphanedUserUploadsJob>.Instance)
                .Execute(CancellationToken.None);

            var states = await database.MediaFiles.AsNoTracking()
                .Where(f => f.Id == used.Id || f.Id == orphan.Id || f.Id == recent.Id || f.Id == recentlyUnused.Id)
                .ToDictionaryAsync(f => f.Id, f => f.Deleted);

            Assert.False(states[used.Id]);
            Assert.True(states[orphan.Id]);
            Assert.False(states[recent.Id]);
            Assert.False(states[recentlyUnused.Id]);

            jobs.Received(1).Create(Arg.Is<Job>(job => job.Type == typeof(PurgeMediaFileJob) &&
                (long)job.Args[0] == orphan.Id && (bool)job.Args[2]), Arg.Any<IState>());
        }
        finally
        {
            var ids = new[] { used.GlobalId, orphan.GlobalId, recent.GlobalId, recentlyUnused.GlobalId };
            await database.MediaFileUsages.Where(u => ids.Contains(u.MediaFileGuid)).ExecuteDeleteAsync();
            await database.Suggestions.Where(s => s.Id == suggestion.Id).ExecuteDeleteAsync();
            await database.MediaFiles.Where(f => ids.Contains(f.GlobalId)).ExecuteDeleteAsync();
        }
    }

    private static MediaFile CreateFile(string name, DateTime createdAt)
    {
        return new MediaFile($"{name}-{Guid.NewGuid():N}.png", Guid.NewGuid(), MediaFolder.UserUploadsId, null)
        {
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
            Processed = true,
        };
    }
}
