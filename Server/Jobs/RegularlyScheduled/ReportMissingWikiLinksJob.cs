namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Models;
using Services;
using Shared.Models.Pages;

/// <summary>
///   Reports public wiki pages and categories that link to wiki pages that don't exist. The Thriveopedia export
///   removes these links, so they should be fixed in the wiki.
/// </summary>
[DisableConcurrentExecution(1000)]
public class ReportMissingWikiLinksJob : IJob
{
    private const string HookName = "WikiWarnings";

    private readonly ApplicationDbContext database;
    private readonly IConfiguration configuration;
    private readonly WikiContentService content;
    private readonly IBackgroundJobClient jobs;

    public ReportMissingWikiLinksJob(ApplicationDbContext database, IConfiguration configuration,
        WikiContentService content, IBackgroundJobClient jobs)
    {
        this.database = database;
        this.configuration = configuration;
        this.content = content;
        this.jobs = jobs;
    }

    public async Task Execute(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration[$"Discord:{HookName}"]))
            return;

        var targets = await WikiLinkTargets.Load(database, cancellationToken);
        var problems = new List<string>();

        var categories = await database.WikiCategories.AsNoTracking().Where(c => c.Introduction != null)
            .OrderBy(c => c.Name).ThenBy(c => c.Id)
            .Select(c => new { c.Name, c.Permalink, c.Introduction }).ToListAsync(cancellationToken);
        foreach (var category in categories)
        {
            AddProblem(problems, $"Category: {category.Name}", WikiRoutes.Category(category.Permalink),
                category.Introduction!, targets);
        }

        var articles = await WikiQueries.Articles(database).OrderBy(p => p.Title).ThenBy(p => p.Id)
            .Select(p => new { p.Title, p.Permalink, p.LatestContent }).ToListAsync(cancellationToken);
        foreach (var article in articles)
        {
            AddProblem(problems, article.Title, WikiRoutes.Article(article.Permalink!), article.LatestContent,
                targets);
        }

        if (problems.Count == 0)
            return;

        var message = $"Wiki pages with links to missing pages: {problems.Count}\n" + string.Join("\n", problems);
        jobs.Enqueue<SendDiscordWebhookMessageJob>(job => job.Execute(HookName, message, CancellationToken.None));
    }

    private void AddProblem(List<string> problems, string title, string path, string markdown,
        WikiLinkTargets targets)
    {
        var missing = content.FindMissingLinks(content.Render(markdown), targets);
        if (missing.Count == 0)
            return;

        // The URL is in angle brackets to not create a Discord embed for each page
        problems.Add($"- {title} <{content.PublicBase}{path}>: {string.Join(", ", missing)}");
    }
}
