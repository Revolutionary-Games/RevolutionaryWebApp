namespace RevolutionaryWebApp.Server.Utilities;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Models;
using Models.Pages;
using Shared.Models.Pages;
using SharedBase.Utilities;

internal static class PageRevisionContent
{
    public static async Task Resolve(ApplicationDbContext database, IDistributedCache cache, VersionedPage page,
        PageVersionDTO versionDTO)
    {
        var pageContent = page.LatestContent;

        // Apply reverse diffs to go from the latest content up to the specified old version
        var otherOldVersions = await database.PageVersions.AsNoTracking()
            .Where(v => v.PageId == page.Id && v.Version > versionDTO.Version).OrderBy(v => v.Version)
            .ToListAsync();

        // Historical versions cannot change, so we can cache them for a long time.
        // We save every 10th version to redis to speed up long history resolves.
        var cacheOptions = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1),
        };

        List<PageVersionDTO> relevantVersions = [versionDTO];
        relevantVersions.AddRange(otherOldVersions.Select(v => v.GetDTO()));

        PageVersionDTO? newestToApplyFrom = null;

        PageVersionDTO? lastSeen = null;

        // First look through the cache
        foreach (var relevantVersion in relevantVersions)
        {
            if (relevantVersion.Version % 10 == 0)
            {
                var cacheKey = $"PageContent:{page.Id}:{relevantVersion.Version}";

                var cached = await cache.GetStringAsync(cacheKey);

                if (cached != null)
                {
                    pageContent = cached;
                    newestToApplyFrom = lastSeen;
                    break;
                }
            }

            lastSeen = relevantVersion;
        }

        if (lastSeen == null)
        {
            // If we got a cached copy of the page we wanted, we are done
            versionDTO.PageContentAtVersion = pageContent;
            return;
        }

        int i = relevantVersions.Count - 1;

        // If we didn't get a cached copy, apply diffs starting from the newest version
        if (newestToApplyFrom != null)
        {
            // We already took the offset into account, so we can just take the index of the next item to process
            i = relevantVersions.IndexOf(newestToApplyFrom);
        }

        for (; i >= 0; --i)
        {
            var oldVersion = relevantVersions[i];
            pageContent = DiffGenerator.Default.ApplyDiff(pageContent, oldVersion.DecodeDiffData());

            // If we just processed a 10th version, cache it for next time
            if (oldVersion.Version % 10 == 0)
            {
                var cacheKey = $"PageContent:{page.Id}:{oldVersion.Version}";
                await cache.SetStringAsync(cacheKey, pageContent, cacheOptions);
            }
        }

        // We should have processed everything now

        versionDTO.PageContentAtVersion = pageContent;
    }
}
