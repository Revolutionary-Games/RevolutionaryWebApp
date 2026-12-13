namespace RevolutionaryWebApp.Server.Jobs.Maintenance;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Services;
using Shared.Models.Pages;

/// <summary>
///   Regenerates the stored full-text search text of all wiki pages, needed after changing how the search text is
///   extracted from the page content
/// </summary>
public class RefreshWikiSearchTextJob : MaintenanceJobBase
{
    private const int BatchSize = 100;

    private readonly WikiContentService wikiContent;

    public RefreshWikiSearchTextJob(ILogger<RefreshWikiSearchTextJob> logger, ApplicationDbContext operationDb,
        NotificationsEnabledDb operationStatusDb, WikiContentService wikiContent) : base(logger, operationDb,
        operationStatusDb)
    {
        this.wikiContent = wikiContent;
    }

    protected override async Task RunOperation(ExecutedMaintenanceOperation operationData,
        CancellationToken cancellationToken)
    {
        // This is a system-wide regeneration, not an edit by the page's last editor
        Database.SuppressModerationJournal = true;

        int checkedPages = 0;
        int updatedPages = 0;
        long lastId = 0;

        while (true)
        {
            var afterId = lastId;
            var pages = await Database.VersionedPages.Where(p => p.Type == PageType.WikiPage && p.Id > afterId)
                .OrderBy(p => p.Id).Take(BatchSize).ToListAsync(cancellationToken);

            if (pages.Count == 0)
                break;

            foreach (var page in pages)
            {
                var searchText = wikiContent.GetSearchText(page.LatestContent);

                if (searchText != page.WikiSearchText)
                {
                    page.WikiSearchText = searchText;
                    ++updatedPages;
                }
            }

            checkedPages += pages.Count;
            lastId = pages[^1].Id;

            await Database.SaveChangesAsync(cancellationToken);

            // Don't keep all the page contents in memory
            foreach (var page in pages)
                Database.Entry(page).State = EntityState.Detached;
        }

        Logger.LogInformation("Refreshed wiki search text: {UpdatedPages} updated out of {CheckedPages} page(s)",
            updatedPages, checkedPages);

        operationData.ExtendedDescription =
            $"Updated search text for {updatedPages} out of {checkedPages} wiki page(s)";
    }
}
