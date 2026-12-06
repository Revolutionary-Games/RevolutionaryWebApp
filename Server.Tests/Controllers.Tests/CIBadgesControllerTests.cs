namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Server.Controllers;
using Server.Models;
using Server.Utilities;
using Shared.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

public class CIBadgesControllerTests
{
    [Fact]
    public async Task BadgesShowBuildAndJobStatuses()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(CIBadgesController).Assembly);
        builder.Services.AddOutputCache();
        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseOutputCache();
        app.MapControllers();

        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        database.CiProjects.Add(new CiProject { Id = 1, Name = "Thrive", DefaultBranch = "master" });
        database.CiProjects.Add(new CiProject { Id = 2, Name = "Private", Public = false });
        database.CiProjects.Add(new CiProject { Id = 3, Name = "Deleted", Deleted = true });
        database.CiProjects.Add(new CiProject { Id = 4, Name = "No builds" });
        database.CiProjects.Add(new CiProject { Id = 5, Name = "No finished builds", DefaultBranch = "main" });

        AddBuild(database, 1, 1, "master", BuildStatus.Failed, true);
        AddBuild(database, 1, 2, "master", BuildStatus.Succeeded, true);

        // Newer builds that shouldn't affect the primary branch badge
        AddBuild(database, 1, 3, "feature", BuildStatus.Failed, true);
        AddBuild(database, 1, 4, "master", BuildStatus.Failed, false);
        AddBuild(database, 1, 5, "master", BuildStatus.Running, true);
        AddBuild(database, 1, 6, "master", BuildStatus.GoingToFail, true, "someone/Thrive");

        AddBuild(database, 2, 1, "master", BuildStatus.Succeeded, true);
        AddBuild(database, 3, 1, "master", BuildStatus.Succeeded, true);
        AddBuild(database, 5, 1, "main", BuildStatus.Running, true);
        AddBuild(database, 5, 2, "master", BuildStatus.Succeeded, true);

        database.CiJobs.Add(new CiJob
        {
            CiProjectId = 1, CiBuildId = 5, CiJobId = 1, JobName = "build", State = CIJobState.Running,
        });
        database.CiJobs.Add(new CiJob
        {
            CiProjectId = 1, CiBuildId = 5, CiJobId = 2, JobName = "lint", State = CIJobState.Finished,
            Succeeded = true,
        });
        database.CiJobs.Add(new CiJob
        {
            CiProjectId = 1, CiBuildId = 5, CiJobId = 3, JobName = "test", State = CIJobState.Finished,
            Succeeded = false,
        });

        await database.SaveChangesAsync();
        await app.StartAsync();
        using var client = app.GetTestClient();

        await CheckBadge(client, "/ci/1/badge.png", CIBadgeState.Succeeded, TimeSpan.FromMinutes(10));
        await CheckBadge(client, "/ci/4/badge.png", CIBadgeState.Unknown, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/5/badge.png", CIBadgeState.Unknown, TimeSpan.FromMinutes(1));

        await CheckBadge(client, "/ci/1/build/1/badge.png", CIBadgeState.Failed, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/1/build/2/badge.png", CIBadgeState.Succeeded, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/1/build/5/badge.png", CIBadgeState.Running, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/1/build/6/badge.png", CIBadgeState.Failed, TimeSpan.FromMinutes(1));

        await CheckBadge(client, "/ci/1/build/5/jobs/1/badge.png", CIBadgeState.Running, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/1/build/5/jobs/2/badge.png", CIBadgeState.Succeeded, TimeSpan.FromMinutes(1));
        await CheckBadge(client, "/ci/1/build/5/jobs/3/badge.png", CIBadgeState.Failed, TimeSpan.FromMinutes(1));

        foreach (var url in new[]
                 {
                     "/ci/2/badge.png", "/ci/2/build/1/badge.png", "/ci/3/badge.png", "/ci/3/build/1/badge.png",
                     "/ci/6/badge.png", "/ci/1/build/100/badge.png", "/ci/1/build/5/jobs/100/badge.png",
                     "/ci/4/build/1/badge.png", "/ci/1/build/100/jobs/1/badge.png",
                 })
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        // Output cache should keep the old result for a while
        var original = await client.GetByteArrayAsync("/ci/1/build/1/badge.png");
        var build = await database.CiBuilds.FirstAsync(b => b.CiProjectId == 1 && b.CiBuildId == 1);
        build.Status = BuildStatus.Succeeded;
        await database.SaveChangesAsync();
        Assert.Equal(original, await client.GetByteArrayAsync("/ci/1/build/1/badge.png"));
    }

    [Theory]
    [InlineData(CIBadgeState.Running)]
    [InlineData(CIBadgeState.Succeeded)]
    [InlineData(CIBadgeState.Failed)]
    [InlineData(CIBadgeState.Unknown)]
    public void GeneratedBadgeHasStateColour(CIBadgeState state)
    {
        using var image = Image.Load<Rgba32>(CIBuildBadgeImages.GenerateBadge(state));
        CheckBadgeImage(image, state);
    }

    private static void AddBuild(ApplicationDbContext database, long projectId, long buildId, string branch,
        BuildStatus status, bool safe, string? fork = null)
    {
        database.CiBuilds.Add(new CiBuild
        {
            CiProjectId = projectId, CiBuildId = buildId, CommitHash = "abc", RemoteRef = $"refs/heads/{branch}",
            Branch = branch, Status = status, IsSafe = safe, ForkRepository = fork,
        });
    }

    private static async Task CheckBadge(HttpClient client, string url, CIBadgeState expectedState,
        TimeSpan expectedCache)
    {
        using var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.Public);
        Assert.Equal(expectedCache, response.Headers.CacheControl.MaxAge);

        using var image = Image.Load<Rgba32>(await response.Content.ReadAsByteArrayAsync());
        CheckBadgeImage(image, expectedState);
    }

    private static void CheckBadgeImage(Image<Rgba32> image, CIBadgeState expectedState)
    {
        Assert.Equal(CIBuildBadgeImages.BadgeHeight, image.Height);
        Assert.True(image.Width > 40);

        var expectedColour = CIBuildBadgeImages.GetStateColour(expectedState);
        var valuePixel = image[image.Width - 4, 3];
        Assert.InRange(valuePixel.R, expectedColour.R - 20, expectedColour.R + 20);
        Assert.InRange(valuePixel.G, expectedColour.G - 20, expectedColour.G + 20);
        Assert.InRange(valuePixel.B, expectedColour.B - 20, expectedColour.B + 20);

        var labelPixel = image[4, 3];
        Assert.InRange(labelPixel.R, 70, 100);
        Assert.InRange(labelPixel.G, 70, 100);
        Assert.InRange(labelPixel.B, 70, 100);
    }
}
