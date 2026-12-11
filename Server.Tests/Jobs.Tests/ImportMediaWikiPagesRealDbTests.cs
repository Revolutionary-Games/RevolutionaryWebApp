namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Jobs.Maintenance;
using Server.Models;
using Server.Models.Pages;
using Server.Services;
using Server.Services.MediaWikiImport;
using Shared.Models.Pages;
using Shared.Services;
using Xunit;

public sealed class ImportMediaWikiPagesRealDbTests : IClassFixture<RealUnitTestDatabaseFixture>, IDisposable
{
    private const string ImageName = "Cell_image.png";

    private readonly RealUnitTestDatabaseFixture fixture;
    private readonly string tempFolder;
    private readonly string token = Guid.NewGuid().ToString("N")[..10];

    public ImportMediaWikiPagesRealDbTests(RealUnitTestDatabaseFixture fixture)
    {
        this.fixture = fixture;
        tempFolder = Path.Combine(Path.GetTempPath(), "revwebapp-mediawiki-import-tests-" + token);
    }

    private string Category => "Importtest" + token;
    private string Organelle => $"Organelle_{token}";
    private string PrivatePage => $"Notes_{token}";

    [Fact]
    public async Task Import_FailsWithoutChangesWhenCategoryIsMissing()
    {
        WriteImportData();
        await using var database = CreateDatabase();

        var operation = await RunImport(database);

        Assert.True(operation.Failed);
        Assert.Contains(Category, operation.ExtendedDescription);
        Assert.Contains(Organelle.Replace('_', ' '), operation.ExtendedDescription);
        Assert.False(await database.VersionedPages.AnyAsync(p => p.Title.Contains(token)));
    }

    [Fact]
    public async Task Import_CreatesPagesAndImagesAndCanBeRerun()
    {
        WriteImportData();
        await using var database = CreateDatabase();

        var category = new WikiCategory { Name = Category, Permalink = Category };
        await database.WikiCategories.AddAsync(category);
        await database.SaveChangesAsync();

        var storage = CreateStorage();
        var operation = await RunImport(database, storage);

        Assert.False(operation.Failed, operation.ExtendedDescription);
        Assert.Contains("Imported 2 page(s) with 1 new image(s), 1 category introduction(s) and 1 redirect(s)",
            operation.ExtendedDescription);

        database.ChangeTracker.Clear();
        var organelle = await database.VersionedPages.SingleAsync(p => p.Permalink == Organelle);
        var image = await database.MediaFiles.Include(m => m.Folder)
            .SingleAsync(m => m.Name == "Cell_image.png" && m.Folder.Name == "MediaWiki Import");

        Assert.Equal(PageType.WikiPage, organelle.Type);
        Assert.Equal(PageVisibility.Public, organelle.Visibility);
        Assert.Equal(category.Id, organelle.WikiCategoryId);
        Assert.True(organelle.WikiWebOnly);
        Assert.Equal(3, organelle.WikiCategoryOrder);
        Assert.Equal(ThriveopediaNotice.Outdated, organelle.ThriveopediaNotice);
        Assert.Equal(new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc), organelle.CreatedAt);
        Assert.Equal(new DateTime(2021, 1, 1, 10, 0, 0, DateTimeKind.Utc), organelle.UpdatedAt);
        Assert.Contains($"media:webp:{image.GlobalId}", organelle.LatestContent);
        Assert.Contains($"[private notes](private-wiki:{PrivatePage})", organelle.LatestContent);
        Assert.Contains("[thrive:compound type=\"glucose\"]Glucose[/thrive:compound]", organelle.LatestContent);
        Assert.Contains("Glucose", organelle.WikiSearchText);

        // Links to redirects keep using the redirect, which is imported as a wiki redirect
        Assert.Contains($"[old name](wiki:Old_{token})", organelle.LatestContent);
        Assert.False(await database.VersionedPages.AnyAsync(p => p.Title == $"Old {token}"));
        var redirect = await database.WikiRedirects.SingleAsync(r => r.FromSlug == $"Old_{token}");
        Assert.Equal(Organelle, redirect.Target);

        var notes = await database.VersionedPages.SingleAsync(p => p.Permalink == PrivatePage);
        Assert.Equal(PageVisibility.VisibleToDevelopers, notes.Visibility);
        Assert.Equal(category.Id, notes.WikiCategoryId);

        var updatedCategory = await database.WikiCategories.SingleAsync(c => c.Id == category.Id);
        Assert.Equal("Category **introduction**.", updatedCategory.Introduction);

        await storage.ReceivedWithAnyArgs(1).UploadFile(null!, null!, null!, false, CancellationToken.None);

        // A second run doesn't duplicate anything
        var secondRun = await RunImport(database, storage);
        Assert.False(secondRun.Failed, secondRun.ExtendedDescription);
        Assert.Contains("Imported 0 page(s) with 0 new image(s), 0 category introduction(s) and 0 redirect(s). " +
            "Skipped 2",
            secondRun.ExtendedDescription);
        await storage.ReceivedWithAnyArgs(1).UploadFile(null!, null!, null!, false, CancellationToken.None);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempFolder))
            Directory.Delete(tempFolder, true);
    }

    private static IUploadFileStorage CreateStorage()
    {
        var storage = Substitute.For<IUploadFileStorage>();
        storage.GetObjectSize(Arg.Any<string>()).Returns(ImageData().Length);
        return storage;
    }

    private static byte[] ImageData()
    {
        return Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    }

    private static string Sha1Base36(byte[] data)
    {
        var value = new System.Numerics.BigInteger(SHA1.HashData(data), isUnsigned: true, isBigEndian: true);
        var builder = new StringBuilder();
        while (value > 0)
        {
            builder.Insert(0, "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(value % 36)]);
            value /= 36;
        }

        return builder.ToString().PadLeft(31, '0');
    }

    private static string Escape(string text)
    {
        return text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t");
    }

    private NotificationsEnabledDb CreateDatabase()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention().Options;
        return new NotificationsEnabledDb(options, Substitute.For<IModelUpdateNotificationSender>());
    }

    private async Task<ExecutedMaintenanceOperation> RunImport(NotificationsEnabledDb database,
        IUploadFileStorage? storage = null)
    {
        var operation = new ExecutedMaintenanceOperation("importMediaWiki");
        await database.ExecutedMaintenanceOperations.AddAsync(operation);
        await database.SaveChangesAsync();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TempFileStorage:Path"] = tempFolder,
            ["BaseUrl"] = "https://origin.example/",
            ["MediaStorage:Download:URL"] = "https://media.example/",
        }).Build();

        var markdown = new MarkdownService(new HtmlSanitizerService(),
            new MarkdownBbCodeService(new MediaLinkConverter(configuration)));

        var job = new ImportMediaWikiPages(NullLogger<ImportMediaWikiPages>.Instance, database, database,
            new LocalTempFileLocks(NullLogger<LocalTempFileLocks>.Instance, configuration),
            Substitute.For<IBackgroundJobClient>(), storage ?? CreateStorage(),
            new WikiContentService(markdown, configuration));

        await job.Execute(operation.Id, CancellationToken.None);

        await database.Entry(operation).ReloadAsync();
        return operation;
    }

    private void WriteImportData()
    {
        var folder = Path.Combine(tempFolder, "mediawiki-import");
        var image = new MediaWikiImage(ImageName, 400, 200, Sha1Base36(ImageData()));
        var imagePath = Path.Combine(folder, "images", image.GetRelativePath());
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        File.WriteAllBytes(imagePath, ImageData());

        var pages = new (int Id, int Namespace, string Title, int Redirect, string Text)[]
        {
            (1, 0, Organelle, 0, $$$"""
                [[Category:{{{Category}}}|3]]
                [[Category:Only_Online]]
                {{Outdated}}
                [[File:{{{ImageName}}}|thumb|A cell]]
                '''Glucose''' {{CompoundIcon|image=GlucoseIcon.png|internalName=glucose}} is food.
                See the [[Private:{{{PrivatePage}}}|private notes]] and the [[Old {{{token}}}|old name]].
                """),
            (2, 100, PrivatePage, 0, $"[[Category:{Category}]]\nSecret notes"),
            (3, 0, $"Old_{token}", 1, $"#REDIRECT [[{Organelle}]]"),
            (4, 14, Category, 0, "Category '''introduction'''."),
            (5, 2, "Some_user", 0, "User page that is not imported"),
        };

        var dump = new StringBuilder();
        dump.Append("--\n-- PostgreSQL database dump\n--\n\n");

        dump.Append("COPY mediawiki.page (page_id, page_namespace, page_title, page_is_redirect, page_latest, " +
            "page_content_model) FROM stdin;\n");
        foreach (var page in pages)
            dump.Append($"{page.Id}\t{page.Namespace}\t{page.Title}\t{page.Redirect}\t{page.Id + 100}\twikitext\n");
        dump.Append("\\.\n\n");

        // An older revision of the first page to check the creation time is the first edit
        dump.Append("COPY mediawiki.revision (rev_id, rev_page, rev_timestamp) FROM stdin;\n");
        dump.Append("50\t1\t2020-01-01 12:00:00+02\n");
        foreach (var page in pages)
            dump.Append($"{page.Id + 100}\t{page.Id}\t2021-01-01 12:00:00+02\n");
        dump.Append("\\.\n\n");

        dump.Append("COPY mediawiki.slot_roles (role_id, role_name) FROM stdin;\n1\tmain\n\\.\n\n");
        dump.Append("COPY mediawiki.content_models (model_id, model_name) FROM stdin;\n1\twikitext\n\\.\n\n");

        dump.Append("COPY mediawiki.slots (slot_revision_id, slot_role_id, slot_content_id) FROM stdin;\n");
        foreach (var page in pages)
            dump.Append($"{page.Id + 100}\t1\t{page.Id + 200}\n");
        dump.Append("\\.\n\n");

        dump.Append("COPY mediawiki.content (content_id, content_model, content_address) FROM stdin;\n");
        foreach (var page in pages)
            dump.Append($"{page.Id + 200}\t1\ttt:{page.Id + 300}\n");
        dump.Append("\\.\n\n");

        dump.Append("COPY mediawiki.redirect (rd_from, rd_namespace, rd_title, rd_interwiki, rd_fragment) " +
            "FROM stdin;\n");
        dump.Append($"3\t0\t{Organelle}\t\t\n\\.\n\n");

        dump.Append("COPY mediawiki.image (img_name, img_size, img_width, img_height, img_major_mime, " +
            "img_minor_mime, img_sha1) FROM stdin;\n");
        dump.Append($"{ImageName}\t256\t400\t200\timage\tpng\t{image.Sha1Base36}\n\\.\n\n");

        dump.Append("COPY mediawiki.text (old_id, old_text, old_flags) FROM stdin;\n");
        foreach (var page in pages)
            dump.Append($"{page.Id + 300}\t{Escape(page.Text)}\tutf-8\n");
        dump.Append("\\.\n\n");

        File.WriteAllText(Path.Combine(folder, "wikidb.dump"), dump.ToString());
    }
}
