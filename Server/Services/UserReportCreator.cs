namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Translations;
using Shared.Models;
using Shared.Models.Suggestions;

/// <summary>
///   Creates user reports about content. Shared by the report API and the server rendered suggestion pages.
/// </summary>
public class UserReportCreator
{
    private const int MaxReportsPerDay = 20;

    private readonly NotificationsEnabledDb database;
    private readonly ILogger<UserReportCreator> logger;

    public UserReportCreator(NotificationsEnabledDb database, ILogger<UserReportCreator> logger)
    {
        this.database = database;
        this.logger = logger;
    }

    public async Task<UserReportCreateResult> Create(User actor, CreateUserReportRequest request)
    {
        if (!Enum.IsDefined(request.Target) || !Enum.IsDefined(request.Reason))
            return Error(400, "Invalid report target or reason");
        if (request.Reason == UserReportReason.Other && string.IsNullOrWhiteSpace(request.Details))
            return Error(400, "Please describe the reason for this report");

        var report = new UserReport
        {
            Target = request.Target, TargetId = request.TargetId, Reason = request.Reason,
            ReporterUserId = actor.Id, Details = request.Details.Trim(),
        };

        TranslationComment? comment = null;

        switch (request.Target)
        {
            case UserReportTarget.User:
                report.TargetUserId = request.TargetId;
                break;
            case UserReportTarget.TranslationComment:
            {
                comment = await database.TranslationComments.FirstOrDefaultAsync(item =>
                    item.Id == request.TargetId && !item.Deleted && item.Value.Language.Project.Enabled);
                if (comment == null)
                    return Error(404, "Not found");

                report.TargetUserId = comment.AuthorUserId;
                report.ContentSnapshot = comment.RawMarkdown;
                report.ContentPath = await TranslationContentPath(comment.ProjectId, comment.LanguageCode,
                    comment.Key);
                break;
            }

            case UserReportTarget.TranslationChange:
            {
                var change = await database.TranslationChanges.AsNoTracking().FirstOrDefaultAsync(item =>
                    item.Id == request.TargetId && item.Value.Language.Project.Enabled);
                if (change == null)
                    return Error(404, "Not found");

                report.TargetUserId = change.ActorUserId;
                report.ContentSnapshot = $"Explanation: {change.OldExplanation} → {change.NewExplanation}\n" +
                    $"{change.OldState} → {change.NewState}\n{change.OldText}\n→\n{change.NewText}";
                report.ContentPath = await TranslationContentPath(change.ProjectId, change.LanguageCode, change.Key);
                break;
            }

            case UserReportTarget.Suggestion:
            {
                // Hidden content can't be reported so that reports don't reveal which hidden IDs exist
                var suggestion = await database.Suggestions.AsNoTracking().FirstOrDefaultAsync(item =>
                    item.Id == request.TargetId && !item.Deleted && !item.Hidden);
                if (suggestion == null)
                    return Error(404, "Not found");

                report.TargetUserId = suggestion.AuthorId;
                report.ContentSnapshot = suggestion.Title + "\n\n" + suggestion.RawMarkdown;
                report.ContentPath = "/suggestions/" + SuggestionRoutes.Suggestion(suggestion.Id, suggestion.Slug);
                break;
            }

            case UserReportTarget.SuggestionComment:
            {
                var suggestionComment = await database.SuggestionComments.AsNoTracking().Include(c => c.Suggestion)
                    .FirstOrDefaultAsync(item => item.Id == request.TargetId && !item.Deleted && !item.Hidden &&
                        !item.Suggestion.Deleted && !item.Suggestion.Hidden);
                if (suggestionComment == null)
                    return Error(404, "Not found");

                report.TargetUserId = suggestionComment.AuthorId;
                report.ContentSnapshot = suggestionComment.RawMarkdown;
                report.ContentPath = "/suggestions/" + SuggestionRoutes.Comment(suggestionComment.SuggestionId,
                    suggestionComment.Suggestion.Slug, suggestionComment.Id);
                break;
            }

            default:
                return Error(400, "Invalid report target");
        }

        if (report.TargetUserId == null)
            return Error(400, "This content does not have a reportable author");

        var target = await database.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == report.TargetUserId);
        if (target == null)
            return Error(404, "Not found");
        if (target.Id == actor.Id)
            return Error(400, "You cannot report yourself");

        report.TargetUserName = target.UserName;

        // Serialise report creation and resolution for the same target account.
        await using var userLock = await UserAdvisoryLock.AcquireAsync(database, target.Id);
        if (await database.UserReports.AnyAsync(item => item.ReporterUserId == actor.Id &&
                item.Target == request.Target && item.TargetId == request.TargetId && item.ResolvedAt == null))
        {
            return Error(409, "You have already reported this content; it is awaiting review");
        }

        // TODO: higher limit for older and more trusted users
        var cutoff = DateTime.UtcNow.AddHours(-24);
        if (await database.UserReports.CountAsync(item => item.ReporterUserId == actor.Id &&
                item.CreatedAt >= cutoff) >= MaxReportsPerDay)
        {
            return Error(429, "Daily report limit reached");
        }

        if (comment != null)
        {
            comment.Reported = true;
            database.Entry(comment).Property(item => item.Reported).IsModified = true;
        }

        await database.UserReports.AddAsync(report);
        await database.SaveChangesAsync();
        logger.LogInformation("User report {ReportId} created by {ActorId} for {TargetId}",
            report.Id, actor.Id, target.Id);

        return new UserReportCreateResult(201, null, report);
    }

    private static UserReportCreateResult Error(int statusCode, string message)
    {
        return new UserReportCreateResult(statusCode, message, null);
    }

    private async Task<string> TranslationContentPath(long projectId, string language, string key)
    {
        var slug = await database.TranslationProjects.Where(project => project.Id == projectId)
            .Select(project => project.Slug).SingleAsync();
        return $"/translations/{slug}/{language}/edit?key={Uri.EscapeDataString(key)}";
    }
}
