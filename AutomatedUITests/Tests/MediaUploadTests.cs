namespace AutomatedUITests.Tests;

using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DevCenterCommunication.Models;
using Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using RevolutionaryWebApp.Server.Authorization;
using RevolutionaryWebApp.Server.Jobs.Pages;
using RevolutionaryWebApp.Server.Models;
using RevolutionaryWebApp.Server.Models.Pages;
using RevolutionaryWebApp.Shared.Models.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

public class MediaUploadTests : IClassFixture<MediaUploadServerFixture>, IClassFixture<WebDriverFixture>
{
    private readonly MediaUploadServerFixture server;
    private readonly WebDriverFixture driver;

    public MediaUploadTests(MediaUploadServerFixture server, WebDriverFixture driver)
    {
        this.server = server;
        this.driver = driver;
    }

    [Fact]
    public async Task MediaUpload_DroppedPngWithLosslessPreviewsBecomesReadyInNewSubfolder()
    {
        const string password = "Media upload UI test password 123!";
        const string fileName = "test-image.png";
        const string folderName = "Upload test";

        var suffix = Guid.NewGuid().ToString("N")[..12];
        var user = new User($"media{suffix}@example.com", "media" + suffix)
        {
            Local = true,
            PasswordHash = Passwords.CreateSaltedPasswordHash(password),
        };
        user.ComputeNormalizedEmail();

        var database = server.DatabaseFixture.Database;
        user.Groups.Add(await database.UserGroups.SingleAsync(group => group.Id == GroupType.Developer));
        database.Users.Add(user);

        var parentFolder = new MediaFolder("Upload parent " + suffix)
        {
            FolderModifyAccess = GroupType.Developer,
            SubFolderModifyAccess = GroupType.Developer,
        };
        database.MediaFolders.Add(parentFolder);
        await database.SaveChangesAsync();

        using var image = new Image<Rgba32>(1, 1);
        using var stream = new MemoryStream();
        await image.SaveAsPngAsync(stream);
        var png = stream.ToArray();

        var root = server.RootUri;
        var page = await driver.NewPage(new Uri(root, "login"));
        try
        {
            await server.InterceptStorageRequests(page, png);
            await driver.WaitUntilBlazorIsLoaded(page);
            await page.Locator(".login-form input[type=email]").FillAsync(user.Email);
            await page.Locator(".login-form input[type=password]").FillAsync(password);
            await page.Locator("#localLoginButton").ClickAsync();
            await Assertions.Expect(page.Locator("#userWidgetLoggedIn")).ToHaveTextAsync(user.UserName);
            await page.Locator("#leftMediaButton").ClickAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = parentFolder.Name, Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "New Folder", Exact = true }).ClickAsync();
            await page.GetByLabel("New Folder Name").FillAsync(folderName);
            await page.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = folderName, Exact = true }).ClickAsync();
            var breadcrumbs = page.GetByRole(AriaRole.Navigation, new() { Name = "breadcrumb" });
            await Assertions.Expect(breadcrumbs.GetByRole(AriaRole.Link, new() { Name = folderName, Exact = true }))
                .ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Upload", Exact = true }))
                .ToBeEnabledAsync();

            await DropPng(page, fileName, png);
            var choice = page.GetByRole(AriaRole.Group, new() { Name = fileName, Exact = true });
            var keepExact = choice.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Keep as exact") });
            var finishResponse = await page.RunAndWaitForResponseAsync(async () =>
                {
                    await keepExact.ClickAsync();

                    // The choice should take effect well before the dialog's automatic lossless fallback.
                    await Assertions.Expect(choice).ToBeHiddenAsync(new() { Timeout = 10000 });
                },
                response => response.Url.EndsWith("/api/v1/MediaFile/finishUpload", StringComparison.Ordinal) &&
                    response.Request.Method == "POST");

            Assert.True(finishResponse.Ok, $"Finish upload failed with HTTP {finishResponse.Status}");

            var row = page.GetByRole(AriaRole.Row).Filter(new()
            {
                Has = page.GetByRole(AriaRole.Link, new() { Name = fileName, Exact = true }),
            });
            var thumbnail = row.GetByRole(AriaRole.Img, new() { Name = "image thumbnail" });
            await Assertions.Expect(row.GetByText("Unprocessed", new() { Exact = true })).ToBeVisibleAsync();

            var job = await server.WaitForProcessingJob();
            Assert.Equal(nameof(ProcessUploadedImageJob.Execute), job.Method.Name);
            await using var scope = server.Host!.Services.CreateAsyncScope();
            var notificationsDb = scope.ServiceProvider.GetRequiredService<NotificationsEnabledDb>();
            var folder = await notificationsDb.MediaFolders.SingleAsync(f => f.Name == folderName &&
                f.ParentFolderId == parentFolder.Id);
            var file = await notificationsDb.MediaFiles.SingleAsync(f => f.FolderId == folder.Id && f.Name == fileName);
            Assert.Equal(user.Id, file.UploadedById);
            Assert.False(file.AllowLossyWebpPreviews);
            Assert.False(file.Processed);
            Assert.Equal(file.Id, Assert.IsType<long>(job.Args[0]));
            var processingPath = file.GetIntermediateProcessingPath();
            Assert.Equal(processingPath, Assert.IsType<string>(job.Args[1]));
            Assert.Equal(png, server.ReadUploadedObject(processingPath));

            // Simulate successful processing and let the real model notifications refresh the open page.
            file.OriginalWidth = image.Width;
            file.OriginalHeight = image.Height;
            file.Processed = true;
            file.BumpUpdatedAt();
            await notificationsDb.SaveChangesAsync();

            await Assertions.Expect(thumbnail).ToBeVisibleAsync();
            await Assertions.Expect(thumbnail).ToHaveJSPropertyAsync("naturalWidth", image.Width);
            await Assertions.Expect(row.GetByRole(AriaRole.Button, new() { Name = "Copy Markdown", Exact = true }))
                .ToBeEnabledAsync();
        }
        finally
        {
            await page.Context.CloseAsync();
        }
    }

    private static async Task DropPng(IPage page, string fileName, byte[] png)
    {
        await using var dataTransfer = await page.EvaluateHandleAsync(
            """
            ({ name, data }) => {
                const bytes = Uint8Array.from(atob(data), character => character.charCodeAt(0));
                const transfer = new DataTransfer();
                transfer.items.add(new File([bytes], name, { type: "image/png" }));
                return transfer;
            }
            """, new { name = fileName, data = Convert.ToBase64String(png) });
        var dragEvent = new { dataTransfer };

        await page.Locator(".block-container").DispatchEventAsync("dragenter", dragEvent);

        // Blazor renders the overlay first and then registers its JavaScript file drop handler.
        var dropArea = page.Locator(".block-overlay[data-drop-listen]");
        await dropArea.WaitForAsync();
        await dropArea.DispatchEventAsync("dragover", dragEvent);
        await dropArea.DispatchEventAsync("drop", dragEvent);
    }
}
