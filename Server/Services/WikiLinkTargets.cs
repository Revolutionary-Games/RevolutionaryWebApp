namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Models;
using Shared.Models.Pages;

/// <summary>
///   The public wiki pages, redirects and categories that links between wiki pages can point to
/// </summary>
public sealed class WikiLinkTargets
{
    private readonly HashSet<string> pages;
    private readonly HashSet<string> categories;

    public WikiLinkTargets(IEnumerable<string> pages, IEnumerable<string> categories)
    {
        this.pages = new HashSet<string>(pages, StringComparer.Ordinal);
        this.categories = new HashSet<string>(categories, StringComparer.Ordinal);
    }

    public static async Task<WikiLinkTargets> Load(ApplicationDbContext database,
        CancellationToken cancellationToken)
    {
        var pages = await WikiQueries.Articles(database).Select(p => p.Permalink!).ToListAsync(cancellationToken);
        var redirects = await database.WikiRedirects.AsNoTracking().Select(r => r.FromSlug)
            .ToListAsync(cancellationToken);
        var categories = await database.WikiCategories.AsNoTracking().Select(c => c.Permalink)
            .ToListAsync(cancellationToken);

        return new WikiLinkTargets(pages.Concat(redirects), categories);
    }

    /// <summary>
    ///   Checks if a public wiki path (relative to the public wiki base URL) points to an existing page
    /// </summary>
    /// <param name="path">The URL escaped path, for example "God_Tools" or "Category:Organelles"</param>
    /// <returns>True if the target exists</returns>
    public bool Exists(string path)
    {
        var slug = Uri.UnescapeDataString(path);

        // The wiki root always shows something (the main page or the page directory)
        if (slug.Length == 0)
            return true;

        if (slug.StartsWith(WikiRoutes.CategoryPrefix, StringComparison.Ordinal))
            return categories.Contains(slug[WikiRoutes.CategoryPrefix.Length..]);

        return pages.Contains(slug);
    }
}
