namespace RevolutionaryWebApp.Server.Tests.Models.Tests.Pages;

using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Server.Models;
using Server.Models.Pages;
using Shared.Models.Enums;
using Xunit;
using static Utilities.UserUtilities;

/// <summary>
///   Checks the access setup of the seeded wiki media folder gives developers and wiki editors equal access
/// </summary>
public sealed class WikiMediaFolderSeedTests : IDisposable
{
    private const MediaFolderPermissions WikiEditPermissions = MediaFolderPermissions.Read |
        MediaFolderPermissions.WriteContent | MediaFolderPermissions.ModifyContent;

    private readonly ApplicationDbContext database;

    public WikiMediaFolderSeedTests()
    {
        database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(nameof(WikiMediaFolderSeedTests) + Guid.NewGuid()).Options);

        // This applies the seed data configured in the model
        database.Database.EnsureCreated();
    }

    [Fact]
    public async Task WikiMediaFolder_DevelopersAndWikiEditorsHaveEqualAccess()
    {
        var folder = await LoadWikiFolder();

        var developer = CreateUserWithGroups(1, GroupType.User, GroupType.Developer);
        var wikiEditor = CreateUserWithGroups(2, GroupType.User, GroupType.WikiEditor);

        Assert.Equal(WikiEditPermissions, folder.ComputePermissions(developer));
        Assert.Equal(WikiEditPermissions, folder.ComputePermissions(wikiEditor));

        // Admins can additionally edit the folder rules
        Assert.Equal(MediaFolderPermissions.All,
            folder.ComputePermissions(CreateUserWithGroups(3, GroupType.Admin)));

        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(CreateUserWithGroups(4, GroupType.User)));
        Assert.Equal(MediaFolderPermissions.None, folder.ComputePermissions(null));
    }

    [Fact]
    public async Task WikiMediaFolder_DevelopersAndWikiEditorsCanModifyEachOthersFiles()
    {
        var folder = await LoadWikiFolder();

        var developer = CreateUserWithGroups(1, GroupType.User, GroupType.Developer);
        var wikiEditor = CreateUserWithGroups(2, GroupType.User, GroupType.WikiEditor);
        var otherUser = CreateUserWithGroups(4, GroupType.User);

        // Default upload settings in the folder and the settings imported MediaWiki images get
        var byDeveloper = CreateFile(folder, developer.Id, GroupType.Developer, GroupType.Developer);
        var byWikiEditor = CreateFile(folder, wikiEditor.Id, GroupType.Developer, GroupType.Developer);
        var imported = CreateFile(folder, null, GroupType.Developer, GroupType.WikiEditor);

        foreach (var file in new[] { byDeveloper, byWikiEditor, imported })
        {
            Assert.True(file.CanBeModifiedBy(developer, folder));
            Assert.True(file.CanBeModifiedBy(wikiEditor, folder));
            Assert.True(file.IsVisibleTo(wikiEditor, folder));
            Assert.False(file.CanBeModifiedBy(otherUser, folder));
            Assert.False(file.IsVisibleTo(otherUser, folder));
        }
    }

    public void Dispose()
    {
        database.Dispose();
    }

    private static MediaFile CreateFile(MediaFolder folder, long? uploader, GroupType visibility,
        GroupType modifyAccess)
    {
        return new MediaFile("image.png", Guid.NewGuid(), folder.Id, uploader)
        {
            MetadataVisibility = visibility,
            ModifyAccess = modifyAccess,
        };
    }

    private async Task<MediaFolder> LoadWikiFolder()
    {
        return await database.MediaFolders.Include(f => f.AccessRules)
            .SingleAsync(f => f.Id == MediaFolder.WikiImagesId);
    }
}
