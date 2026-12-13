namespace RevolutionaryWebApp.Server.Jobs.Maintenance;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Controllers.Pages;
using DevCenterCommunication.Models;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Pages;
using Services;
using Services.MediaWikiImport;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Pages;
using Utilities;

/// <summary>
///   Imports the latest version of all content pages from the old MediaWiki based developer wiki into the new wiki.
///   Reads a plain-text PostgreSQL dump of the MediaWiki database and the MediaWiki <c>images</c> folder from
///   <c>temp/mediawiki-import</c>. Edit history and users are not imported, and only images used by the imported
///   pages are uploaded. Already existing pages (same title or permalink) are skipped, so this can be re-run.
/// </summary>
/// <remarks>
///   <para>
///     Wiki categories are not created automatically. Before anything is imported, all categories the pages need are
///     checked to exist in the new wiki, and the import fails with a list of the missing ones otherwise.
///   </para>
/// </remarks>
[DisableConcurrentExecution(3600)]
public class ImportMediaWikiPages : MaintenanceJobBase
{
    private const string ImportFolder = "mediawiki-import";
    private const string ImagesFolder = "images";
    private const string ImportMediaFolderName = "MediaWiki Import";
    private const string ImportEditComment = "Imported from the old wiki";

    /// <summary>
    ///   MediaWiki category for public pages that have no category. The old wiki's guidance was to put pages that
    ///   don't have a category otherwise into "Thrive" (which is mapped to "General" in the new wiki).
    /// </summary>
    private const string FallbackCategory = "Thrive";

    /// <summary>
    ///   MediaWiki category for private pages (none of which had a category in MediaWiki)
    /// </summary>
    private const string FallbackPrivateCategory = "Private";

    private const int MaxReportedWarnings = 25;

    /// <summary>
    ///   Generic categories that are only used for a page if it doesn't have a more specific one (pages in MediaWiki
    ///   can have multiple categories, but only one in the new wiki)
    /// </summary>
    private static readonly HashSet<string> LowPriorityCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thrive",
    };

    /// <summary>
    ///   Categories that are converted to the "web only" flag (exclude from the Thriveopedia export) instead of being
    ///   a category
    /// </summary>
    private static readonly HashSet<string> WebOnlyCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Only_Online", "OnlyOnline",
    };

    /// <summary>
    ///   Explicit mapping from MediaWiki category names (database keys, with underscores) to category permalinks in
    ///   the new wiki. Only needed for categories that have been renamed. Other categories are matched
    ///   case-insensitively by permalink or name.
    /// </summary>
    private static readonly Dictionary<string, string> CategoryMapping = new(StringComparer.OrdinalIgnoreCase)
    {
        // The general category for pages that don't fit anywhere more specific
        ["Thrive"] = "General",
    };

    /// <summary>
    ///   Namespaces that are imported as pages
    /// </summary>
    private static readonly Dictionary<int, PageVisibility> ImportedNamespaces = new()
    {
        [MediaWikiTitle.MainNamespace] = PageVisibility.Public,
        [MediaWikiTitle.PrivateNamespace] = PageVisibility.VisibleToDevelopers,
    };

    private readonly ILocalTempFileLocks tempFileLocks;
    private readonly IBackgroundJobClient jobClient;
    private readonly IUploadFileStorage fileStorage;
    private readonly WikiContentService wikiContent;

    public ImportMediaWikiPages(ILogger<ImportMediaWikiPages> logger, ApplicationDbContext operationDb,
        NotificationsEnabledDb operationStatusDb, ILocalTempFileLocks tempFileLocks, IBackgroundJobClient jobClient,
        IUploadFileStorage fileStorage, WikiContentService wikiContent) : base(logger, operationDb,
        operationStatusDb)
    {
        this.tempFileLocks = tempFileLocks;
        this.jobClient = jobClient;
        this.fileStorage = fileStorage;
        this.wikiContent = wikiContent;
    }

    protected override async Task RunOperation(ExecutedMaintenanceOperation operationData,
        CancellationToken cancellationToken)
    {
        var folder = tempFileLocks.GetTempFilePath(ImportFolder);

        using var folderLock = await tempFileLocks.LockAsync(folder, cancellationToken);

        var dumpFile = FindDumpFile(folder);
        if (dumpFile == null)
        {
            Logger.LogWarning("Could not find a single MediaWiki database dump (.dump / .sql) in {Folder}", folder);
            operationData.Failed = true;
            operationData.ExtendedDescription = $"Could not find a single MediaWiki database dump in {ImportFolder}";
            return;
        }

        var imagesFolder = Path.Combine(folder, ImagesFolder);
        if (!Directory.Exists(imagesFolder))
        {
            Logger.LogWarning("MediaWiki images folder {Folder} doesn't exist, no images can be imported",
                imagesFolder);
        }

        Logger.LogInformation("Reading MediaWiki dump from {DumpFile}", dumpFile);
        var dump = await MediaWikiDump.Load(dumpFile, cancellationToken);
        Logger.LogInformation("Read {Count} MediaWiki pages and {ImageCount} images", dump.Pages.Count,
            dump.Images.Count);

        var categories = await Database.WikiCategories.ToListAsync(cancellationToken);

        var plan = CreatePlan(dump, categories);

        // Convert everything once with placeholder images to validate things and find out which images are needed
        var placeholderImages = new Dictionary<string, MediaWikiImageTarget>(StringComparer.Ordinal);
        foreach (var image in dump.Images.Values)
        {
            if (File.Exists(Path.Combine(imagesFolder, image.GetRelativePath())))
            {
                placeholderImages[image.Name] = new MediaWikiImageTarget(image.Name, Guid.Empty, image.Width,
                    image.Height);
            }
        }

        var missingCategories = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var neededImages = new HashSet<string>(StringComparer.Ordinal);

        foreach (var page in plan.Pages)
        {
            var conversion = Convert(page.Source, plan, placeholderImages);
            ApplyCategories(page, conversion, plan, missingCategories);

            if (!page.Skip)
                neededImages.UnionWith(conversion.UsedImages);
        }

        if (missingCategories.Count > 0)
        {
            var missing = string.Join("; ", missingCategories.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c =>
                $"{DescribeCategory(c.Key)} (used by: {string.Join(", ", c.Value.Take(5))}" +
                $"{(c.Value.Count > 5 ? ", ..." : string.Empty)})"));

            Logger.LogError("Cannot import MediaWiki pages as wiki categories are missing: {Missing}", missing);
            operationData.Failed = true;
            operationData.ExtendedDescription =
                "Create the missing wiki categories (or add them to the category mapping) before importing. " +
                $"Missing: {missing}";
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var mediaFolder = await GetOrCreateMediaFolder(cancellationToken);
        var (images, uploadedImages) = await ImportImages(dump, neededImages, imagesFolder, mediaFolder,
            cancellationToken);

        int imported = 0;
        int skipped = 0;
        int errors = 0;
        var warnings = new List<string>();

        foreach (var page in plan.Pages)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            if (page.Skip)
            {
                if (page.SkipReason != null)
                    Logger.LogInformation("Skipping {Title}: {Reason}", page.Title, page.SkipReason);

                ++skipped;
                continue;
            }

            var conversion = Convert(page.Source, plan, images);

            foreach (var warning in conversion.Warnings)
            {
                Logger.LogWarning("MediaWiki import of {Title}: {Warning}", page.Title, warning);
                warnings.Add($"{page.Title}: {warning}");
            }

            try
            {
                if (await SavePage(page, conversion, cancellationToken))
                {
                    ++imported;
                }
                else
                {
                    ++skipped;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Logger.LogError(e, "Failed to import MediaWiki page {Title}", page.Title);
                ++errors;
            }
        }

        var introductions = await ImportCategoryIntroductions(plan, images, cancellationToken);
        var redirects = await ImportRedirects(plan, cancellationToken);

        if (imported > 0 || redirects > 0)
        {
            // Lots of pages were added, so clear the entire wiki from the CDN
            ClearWikiCDNCacheJob.LayoutChanged(jobClient);
        }

        if (imported < 1 && errors > 0)
            operationData.Failed = true;

        var summary = $"Imported {imported} page(s) with {uploadedImages} new image(s), {introductions} " +
            $"category introduction(s) and {redirects} redirect(s). Skipped {skipped} page(s). Errors: {errors}. " +
            $"Conversion warnings: {warnings.Count} (see the server log).";

        if (warnings.Count > 0)
        {
            summary += " First warnings: " + string.Join(" | ", warnings.Take(MaxReportedWarnings));
        }

        Logger.LogInformation("MediaWiki import finished: {Summary}", summary);
        operationData.ExtendedDescription = summary;
    }

    private static string? FindDumpFile(string folder)
    {
        if (!Directory.Exists(folder))
            return null;

        var candidates = Directory.EnumerateFiles(folder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dump" or ".sql").ToList();

        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>
    ///   Decides which pages to import and what their titles and permalinks will be in the new wiki
    /// </summary>
    private static ImportPlan CreatePlan(MediaWikiDump dump, List<WikiCategory> categories)
    {
        var plan = new ImportPlan();
        var usedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var page in dump.Pages)
        {
            plan.AllPages[(page.Namespace, page.Title)] = page;
        }

        foreach (var page in dump.Pages.OrderBy(p => p.Namespace).ThenBy(p => p.Title, StringComparer.Ordinal))
        {
            if (page.Namespace == MediaWikiTitle.CategoryNamespace && !page.IsRedirect)
            {
                plan.CategoryPages.Add(page);
                continue;
            }

            // TODO: user pages, talk pages, the project namespace ("About") and the MediaWiki namespace (sidebar,
            // custom CSS and JS) are not imported. Templates are converted where they are used and files are
            // imported when a page uses them.
            if (!ImportedNamespaces.TryGetValue(page.Namespace, out var visibility))
                continue;

            // Redirects become wiki redirects (aliases), which links to them keep using
            if (page.IsRedirect || WikitextConverter.GetRedirectTarget(page.Text) != null)
            {
                if (visibility == PageVisibility.Public)
                    plan.RedirectPages.Add(page);

                continue;
            }

            var title = page.DisplayTitle;

            // TODO: MediaWiki subpages (titles with a slash) are not supported as a hierarchy, they are imported as
            // separate pages with the slash replaced in the permalink
            var slug = WikiRoutes.GenerateSlug(title);

            if (!usedSlugs.Add(slug))
            {
                // Private pages may have the same name as a public page
                slug = WikiRoutes.GenerateSlug("Private " + title);
                title = "Private: " + title;
                usedSlugs.Add(slug);
            }

            var importPage = new ImportPage(page, title, slug, visibility);

            if (page.ContentModel != "wikitext")
            {
                importPage.Skip = true;
                importPage.SkipReason = $"unsupported content model {page.ContentModel}";
            }
            else if (!WikiRoutes.IsArticleSlug(slug) || title.Length > AppInfo.MaxPageTitleLength)
            {
                importPage.Skip = true;
                importPage.SkipReason = $"invalid title or permalink for the new wiki ({slug})";
            }

            plan.Pages.Add(importPage);
            plan.Links[(page.Namespace, page.Title)] =
                new MediaWikiLinkTarget(slug, visibility == PageVisibility.VisibleToDevelopers);
        }

        foreach (var category in categories)
        {
            plan.CategoriesByKey.TryAdd(category.Permalink, category);
            plan.CategoriesByKey.TryAdd(category.Name.Replace(' ', '_'), category);
        }

        // Mapped categories are only matched through the mapping
        foreach (var (key, permalink) in CategoryMapping)
        {
            var category = categories.FirstOrDefault(c =>
                string.Equals(c.Permalink, permalink, StringComparison.OrdinalIgnoreCase));

            if (category != null)
            {
                plan.CategoriesByKey[key] = category;
            }
            else
            {
                plan.CategoriesByKey.Remove(key);
                plan.UnresolvedMappings.Add(key);
            }
        }

        // Redirects are decided last as resolving their targets needs the pages and categories
        foreach (var page in plan.RedirectPages)
            PlanRedirect(plan, page, usedSlugs);

        return plan;
    }

    private static void PlanRedirect(ImportPlan plan, MediaWikiPage page, HashSet<string> usedSlugs)
    {
        var slug = WikiRoutes.GenerateSlug(page.DisplayTitle);
        var target = ResolveFinalTarget(plan, page.Namespace, page.Title);

        if (!WikiRoutes.IsArticleSlug(slug) || usedSlugs.Contains(slug))
        {
            plan.SkippedRedirects.Add((page.Title, $"its permalink {slug} is invalid or used by a page"));
            return;
        }

        if (target == null || target.Private)
        {
            plan.SkippedRedirects.Add((page.Title, "it doesn't point to an imported public page"));
            return;
        }

        // Point to the final target directly to not make visitors go through multiple redirects
        var destination = target.Slug;
        if (target.Fragment != null)
        {
            var withSection = destination + "#" + WikitextConverter.SectionId(target.Fragment);
            if (WikiRoutes.IsValidRedirectTarget(withSection))
                destination = withSection;
        }

        if (!WikiRoutes.IsValidRedirectTarget(destination) || target.Slug == slug)
        {
            plan.SkippedRedirects.Add((page.Title, $"it has an invalid target {destination}"));
            return;
        }

        plan.Redirects[(page.Namespace, page.Title)] = new PlannedRedirect(slug, destination);
    }

    private static string DescribeCategory(string mediaWikiKey)
    {
        return CategoryMapping.TryGetValue(mediaWikiKey, out var mapped) ?
            $"{mapped} (old category {mediaWikiKey})" :
            mediaWikiKey;
    }

    /// <summary>
    ///   Resolves the final page or category a title refers to, following any redirects. Returns null if the
    ///   target will not exist in the new wiki.
    /// </summary>
    private static MediaWikiLinkTarget? ResolveFinalTarget(ImportPlan plan, int ns, string key)
    {
        // Follow redirects (with a limit in case of loops)
        string? fragment = null;
        for (int i = 0; i < 10; ++i)
        {
            if (plan.Links.TryGetValue((ns, key), out var target))
                return fragment != null ? target with { Fragment = fragment } : target;

            // Redirects to categories point to the category page in the new wiki
            if (ns == MediaWikiTitle.CategoryNamespace)
            {
                var slug = plan.FindCategory(key)?.Permalink ??
                    WikiRoutes.GenerateSlug(MediaWikiTitle.ToDisplayTitle(key));
                return new MediaWikiLinkTarget(WikiRoutes.CategoryPrefix + slug, false, fragment);
            }

            if (!plan.AllPages.TryGetValue((ns, key), out var page))
                return null;

            if (page.Redirect != null && page.Redirect.Interwiki == null)
            {
                ns = page.Redirect.Namespace;
                key = page.Redirect.Title;
                fragment ??= page.Redirect.Fragment;
                continue;
            }

            var redirectTarget = WikitextConverter.GetRedirectTarget(page.Text);
            if (redirectTarget == null)
                return null;

            var (targetTitle, targetFragment) = MediaWikiTitle.SplitFragment(redirectTarget);
            fragment ??= targetFragment;

            (ns, key) = MediaWikiTitle.Parse(targetTitle);
        }

        return null;
    }

    /// <summary>
    ///   Resolves where a link in page content should point to. Links to redirects that are imported as wiki
    ///   redirects keep using the redirect, others go directly to the final target.
    /// </summary>
    private static MediaWikiLinkTarget? ResolveLink(ImportPlan plan, int ns, string key)
    {
        if (plan.Redirects.TryGetValue((ns, key), out var redirect))
            return new MediaWikiLinkTarget(redirect.Slug, false);

        return ResolveFinalTarget(plan, ns, key);
    }

    private static MediaWikiConversionResult Convert(MediaWikiPage page, ImportPlan plan,
        IReadOnlyDictionary<string, MediaWikiImageTarget> images)
    {
        var context = new MediaWikiConversionContext((ns, key) => ResolveLink(plan, ns, key),
            images.GetValueOrDefault,
            key => plan.FindCategory(key)?.Permalink);

        return WikitextConverter.Convert(page.Text, page.DisplayTitle, context);
    }

    /// <summary>
    ///   Picks the single category the page will have in the new wiki
    /// </summary>
    private static void ApplyCategories(ImportPage page, MediaWikiConversionResult conversion, ImportPlan plan,
        Dictionary<string, List<string>> missingCategories)
    {
        page.WebOnly = conversion.Categories.Any(c => WebOnlyCategories.Contains(c));

        var candidates = conversion.Categories.Where(c => !WebOnlyCategories.Contains(c)).ToList();
        var primary = candidates.FirstOrDefault(c => !LowPriorityCategories.Contains(c)) ??
            candidates.FirstOrDefault() ??
            (page.Visibility == PageVisibility.VisibleToDevelopers ? FallbackPrivateCategory : FallbackCategory);

        if (candidates.Count > 1)
        {
            // TODO: pages can only have one category in the new wiki, so the others are dropped
            page.DroppedCategories = candidates.Where(c => c != primary).ToList();
        }

        if (conversion.CategorySortKeys.TryGetValue(primary, out var sortKey))
        {
            // Numeric sort keys were used to order pages (like the stages), others only affected grouping
            if (int.TryParse(sortKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out var order))
            {
                page.CategoryOrder = order;
            }
            else
            {
                page.DroppedSortKey = sortKey;
            }
        }

        var category = plan.FindCategory(primary);
        if (category != null)
        {
            page.Category = category;
            return;
        }

        // Skipped pages don't need their category to exist
        if (page.Skip)
            return;

        if (!missingCategories.TryGetValue(primary, out var users))
        {
            users = [];
            missingCategories[primary] = users;
        }

        users.Add(page.Title);
    }

    /// <summary>
    ///   Media file names must fit the length limit and have a lower case extension for image processing
    /// </summary>
    private static string MediaFileName(string mediaWikiName)
    {
        const int maxLength = 100;

        var extension = Path.GetExtension(mediaWikiName).ToLowerInvariant();

        var baseName = Path.GetFileNameWithoutExtension(mediaWikiName).Replace('/', '_');

        if (baseName.Length + extension.Length > maxLength)
            baseName = baseName[..(maxLength - extension.Length)];

        return baseName + extension;
    }

    private async Task<MediaFolder> GetOrCreateMediaFolder(CancellationToken cancellationToken)
    {
        var folder = await Database.MediaFolders.FirstOrDefaultAsync(
            f => f.ParentFolderId == MediaFolder.WikiImagesId && f.Name == ImportMediaFolderName, cancellationToken);

        if (folder != null)
            return folder;

        var parent = await Database.MediaFolders.Include(f => f.AccessRules)
                .FirstOrDefaultAsync(f => f.Id == MediaFolder.WikiImagesId, cancellationToken) ??
            throw new Exception("The wiki media folder doesn't exist");

        folder = new MediaFolder(ImportMediaFolderName)
        {
            ParentFolderId = parent.Id,
            ContentReadAccess = parent.ContentReadAccess,
            ContentWriteAccess = parent.ContentWriteAccess,
            SubFolderModifyAccess = parent.SubFolderModifyAccess,
            FolderModifyAccess = parent.SubFolderModifyAccess,
        };

        foreach (var rule in parent.AccessRules)
        {
            folder.AccessRules.Add(rule.CloneWithoutFolder());
        }

        await Database.MediaFolders.AddAsync(folder, cancellationToken);
        await Database.SaveChangesAsync(cancellationToken);

        Logger.LogInformation("Created media folder {Name} for the imported wiki images", ImportMediaFolderName);
        return folder;
    }

    private async Task<(Dictionary<string, MediaWikiImageTarget> Images, int Uploaded)> ImportImages(
        MediaWikiDump dump, HashSet<string> neededImages, string imagesFolder, MediaFolder mediaFolder,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, MediaWikiImageTarget>(StringComparer.Ordinal);
        int uploaded = 0;

        // Deleted files must be included here as they still reserve their name in the folder until they are purged
        var existing = await Database.MediaFiles.AsNoTracking()
            .Where(m => m.FolderId == mediaFolder.Id).ToListAsync(cancellationToken);

        foreach (var imageName in neededImages.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var image = dump.Images[imageName];
            var name = MediaFileName(image.Name);

            var existingFile = existing.FirstOrDefault(m => m.Name == name);
            if (existingFile != null)
            {
                if (existingFile.Deleted)
                {
                    Logger.LogWarning("Image {Name} exists in the import media folder but is deleted, not " +
                        "re-uploading it. Restore or purge the deleted media file to import it", imageName);
                    continue;
                }

                result[imageName] = new MediaWikiImageTarget(name, existingFile.GlobalId, image.Width, image.Height);
                continue;
            }

            var sourceFile = Path.Combine(imagesFolder, image.GetRelativePath());

            var data = await File.ReadAllBytesAsync(sourceFile, cancellationToken);
            if (!image.MatchesHash(SHA1.HashData(data)))
            {
                Logger.LogWarning("Image {Name} doesn't match the hash in the MediaWiki database, the images folder " +
                    "may be from a different time than the database dump", imageName);
            }

            if (!AppInfo.MediaFileTypes.Contains(Path.GetExtension(name)))
            {
                // TODO: the new wiki media storage doesn't support all image types MediaWiki did (for example SVG)
                Logger.LogWarning("Image {Name} has an unsupported type for the new wiki, skipping it", imageName);
                continue;
            }

            Logger.LogInformation("Uploading MediaWiki image {Name}", imageName);
            var mediaFile = await LocalMediaImport.UploadImage(Database, jobClient, fileStorage, Logger, sourceFile,
                name, mediaFolder, GroupType.WikiEditor);

            result[imageName] = new MediaWikiImageTarget(name, mediaFile.GlobalId, image.Width, image.Height);
            existing.Add(mediaFile);
            ++uploaded;
        }

        return (result, uploaded);
    }

    private async Task<bool> SavePage(ImportPage page, MediaWikiConversionResult conversion,
        CancellationToken cancellationToken)
    {
        if (await Database.VersionedPages.AnyAsync(p => p.Type == PageType.WikiPage &&
                (p.Permalink == page.Slug || p.Title == page.Title), cancellationToken))
        {
            Logger.LogInformation("Wiki page {Title} ({Slug}) already exists, skipping", page.Title, page.Slug);
            return false;
        }

        if (page.Category == null)
            throw new InvalidOperationException("Page doesn't have a category");

        if (page.DroppedSortKey != null)
        {
            Logger.LogWarning("MediaWiki import of {Title}: non-numeric category sort key \"{Key}\" was dropped",
                page.Title, page.DroppedSortKey);
        }

        if (page.DroppedCategories is { Count: > 0 })
        {
            Logger.LogWarning("MediaWiki import of {Title}: only one category is supported, using {Category} and " +
                "dropping: {Dropped}", page.Title, page.Category.Name, string.Join(", ", page.DroppedCategories));
        }

        var content = conversion.Markdown;

        if (content.Length > AppInfo.MaxPageLength)
            throw new InvalidOperationException("Converted page is too long");

        if (!BasePageController.CheckPageContentRespectsLimits(content, out _))
            throw new InvalidOperationException("Converted page uses too many images");

        await using var transaction = await MediaFileLifecycle.BeginTransaction(Database, cancellationToken);

        var unavailable = await MediaFileLifecycle.FindUnavailablePageMedia(Database, content);
        if (unavailable != null)
        {
            throw new InvalidOperationException(
                $"Cannot import a page that references unavailable media {unavailable.Value.Id}");
        }

        var newPage = new VersionedPage(page.Title)
        {
            Type = PageType.WikiPage,
            Permalink = page.Slug,
            Visibility = page.Visibility,
            LatestContent = content,
            LastEditComment = ImportEditComment,
            WikiCategoryId = page.Category.Id,
            WikiWebOnly = page.WebOnly,
            WikiCategoryOrder = page.CategoryOrder,
            ThriveopediaNotice = conversion.Notice,
            ThriveopediaStages = conversion.Stages,
            WikiSearchText = wikiContent.GetSearchText(content),
            PublishedAt = page.Source.FirstEdit,
            CreatedAt = page.Source.FirstEdit,
            UpdatedAt = page.Source.LastEdit,
        };

        await Database.VersionedPages.AddAsync(newPage, cancellationToken);
        await Database.SaveChangesAsync(cancellationToken);

        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        Logger.LogInformation("Imported MediaWiki page {Title} as {Slug}", page.Title, page.Slug);

        // Images are processed in the background, so update the used media list once that is surely done
        jobClient.Schedule<UpdatePageUsedMediaJob>(x => x.Execute(newPage.Id, CancellationToken.None),
            TimeSpan.FromMinutes(30));

        return true;
    }

    /// <summary>
    ///   Uses the text of MediaWiki category pages as the introduction of the matching categories, if they don't
    ///   have one already
    /// </summary>
    private async Task<int> ImportCategoryIntroductions(ImportPlan plan,
        Dictionary<string, MediaWikiImageTarget> images, CancellationToken cancellationToken)
    {
        int updated = 0;

        foreach (var page in plan.CategoryPages)
        {
            var category = plan.FindCategory(page.Title);

            if (category == null)
            {
                Logger.LogInformation("No wiki category matches MediaWiki category {Title}, not importing its text",
                    page.Title);
                continue;
            }

            var conversion = Convert(page, plan, images);

            // TODO: category hierarchy (categories of category pages) is not imported, set parents manually
            if (string.IsNullOrWhiteSpace(category.Introduction) && conversion.Markdown.Length > 0)
            {
                if (conversion.UsedImages.Count > 0)
                {
                    // TODO: category introductions don't track used media, so images there are not supported
                    Logger.LogWarning("MediaWiki category {Title} introduction uses images, skipping it", page.Title);
                    continue;
                }

                category.Introduction = conversion.Markdown.Length > 16000 ?
                    conversion.Markdown[..16000] :
                    conversion.Markdown;

                if (category.ThriveopediaStages == ThriveopediaStages.Unrestricted)
                    category.ThriveopediaStages = conversion.Stages;

                category.BumpUpdatedAt();
                ++updated;

                foreach (var warning in conversion.Warnings)
                    Logger.LogWarning("MediaWiki import of category {Title}: {Warning}", page.Title, warning);
            }
        }

        if (updated > 0)
            await Database.SaveChangesAsync(cancellationToken);

        return updated;
    }

    /// <summary>
    ///   Creates wiki redirects for the MediaWiki redirect pages
    /// </summary>
    private async Task<int> ImportRedirects(ImportPlan plan, CancellationToken cancellationToken)
    {
        int created = 0;

        foreach (var (title, reason) in plan.SkippedRedirects)
            Logger.LogInformation("MediaWiki redirect {Title} is not imported as {Reason}", title, reason);

        foreach (var (slug, destination) in plan.Redirects.Values)
        {
            if (await Database.WikiRedirects.AnyAsync(r => r.FromSlug == slug, cancellationToken) ||
                await Database.VersionedPages.AnyAsync(p => p.Type == PageType.WikiPage && p.Permalink == slug,
                    cancellationToken))
            {
                Logger.LogInformation("Wiki redirect or page {Slug} already exists, skipping redirect", slug);
                continue;
            }

            await Database.WikiRedirects.AddAsync(new WikiRedirect(slug, destination), cancellationToken);
            await Database.SaveChangesAsync(cancellationToken);

            Logger.LogInformation("Imported MediaWiki redirect {Slug} -> {Target}", slug, destination);
            ++created;
        }

        return created;
    }

    private record PlannedRedirect(string Slug, string Destination);

    private class ImportPlan
    {
        public List<ImportPage> Pages { get; } = [];
        public List<MediaWikiPage> CategoryPages { get; } = [];

        public Dictionary<(int Namespace, string Title), MediaWikiPage> AllPages { get; } = new();

        /// <summary>
        ///   Link targets of the pages that will exist in the new wiki
        /// </summary>
        public Dictionary<(int Namespace, string Title), MediaWikiLinkTarget> Links { get; } = new();

        /// <summary>
        ///   New wiki categories by permalink, name (with underscores) and the explicit mapping
        /// </summary>
        public Dictionary<string, WikiCategory> CategoriesByKey { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        ///   Redirect pages from MediaWiki that become wiki redirects
        /// </summary>
        public List<MediaWikiPage> RedirectPages { get; } = [];

        /// <summary>
        ///   Redirect pages that become wiki redirects, by their MediaWiki namespace and title
        /// </summary>
        public Dictionary<(int Namespace, string Title), PlannedRedirect> Redirects { get; } = new();

        public List<(string Title, string Reason)> SkippedRedirects { get; } = [];

        /// <summary>
        ///   Category mappings whose target category doesn't exist
        /// </summary>
        public HashSet<string> UnresolvedMappings { get; } = new(StringComparer.OrdinalIgnoreCase);

        public WikiCategory? FindCategory(string mediaWikiKey)
        {
            if (UnresolvedMappings.Contains(mediaWikiKey))
                return null;

            return CategoriesByKey.GetValueOrDefault(mediaWikiKey) ?? CategoriesByKey.GetValueOrDefault(
                WikiRoutes.GenerateSlug(MediaWikiTitle.ToDisplayTitle(mediaWikiKey)));
        }
    }

    private class ImportPage(MediaWikiPage source, string title, string slug, PageVisibility visibility)
    {
        public MediaWikiPage Source { get; } = source;
        public string Title { get; } = title;
        public string Slug { get; } = slug;
        public PageVisibility Visibility { get; } = visibility;

        public bool Skip { get; set; }
        public string? SkipReason { get; set; }

        public WikiCategory? Category { get; set; }
        public List<string>? DroppedCategories { get; set; }
        public bool WebOnly { get; set; }
        public int? CategoryOrder { get; set; }
        public string? DroppedSortKey { get; set; }
    }
}
