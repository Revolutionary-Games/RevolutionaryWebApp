namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Jobs;
using Markdig;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Models;
using Models.Suggestions;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Shared.Utilities;
using SharedBase.Utilities;
using Utilities;

/// <summary>
///   Sends notifications about suggestion events: Discord webhooks and user notifications (to subscribers and
///   mentioned users)
/// </summary>
public class SuggestionNotifier
{
    /// <summary>
    ///   Webhook that gets only new suggestions
    /// </summary>
    public const string CreatedHook = "SuggestionCreated";

    /// <summary>
    ///   Webhook that gets all suggestion events (new suggestions, comments and status changes)
    /// </summary>
    public const string EventsHook = "SuggestionEvents";

    private const int ExcerptLength = 300;

    private readonly ApplicationDbContext database;
    private readonly IBackgroundJobClient jobClient;
    private readonly IConfiguration configuration;

    public SuggestionNotifier(ApplicationDbContext database, IBackgroundJobClient jobClient,
        IConfiguration configuration)
    {
        this.database = database;
        this.jobClient = jobClient;
        this.configuration = configuration;
    }

    /// <summary>
    ///   Makes user text safe to post to Discord (prevents pinging everyone or specific users or roles)
    /// </summary>
    public static string EscapeForDiscord(string text)
    {
        return text.Replace("@", "@​");
    }

    public static string CreateExcerpt(string markdown)
    {
        var plain = Markdown.ToPlainText(markdown).Replace('\n', ' ').Trim();
        return plain.Length > ExcerptLength ? plain[..ExcerptLength].TrimEnd() + "…" : plain;
    }

    public async Task OnSuggestionCreated(Suggestion suggestion, User author, CancellationToken cancellationToken)
    {
        var message = $"**New suggestion** by {EscapeForDiscord(UserAvatars.DisplayName(author))}: " +
            $"{EscapeForDiscord(suggestion.Title)}\n{SuggestionUrl(suggestion)}";

        var excerpt = CreateExcerpt(suggestion.RawMarkdown);
        if (excerpt.Length > 0)
            message += "\n> " + EscapeForDiscord(excerpt);

        SendDiscord(CreatedHook, message);
        SendDiscord(EventsHook, message);

        await NotifyMentions(suggestion.RawMarkdown, author, $"suggestion:{suggestion.Id}",
            $"{author.UserName} mentioned you in the suggestion \"{suggestion.Title}\".",
            RelativePath(suggestion), cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task OnCommentAdded(Suggestion suggestion, SuggestionComment comment, User author,
        CancellationToken cancellationToken)
    {
        var path = RelativePath(suggestion) + "#comment-" + comment.Id;

        var message = $"**New comment** by {EscapeForDiscord(UserAvatars.DisplayName(author))} on " +
            $"{EscapeForDiscord(suggestion.Title)}\n{SuggestionUrl(suggestion)}#comment-{comment.Id}\n> " +
            EscapeForDiscord(CreateExcerpt(comment.RawMarkdown));
        SendDiscord(EventsHook, message);

        var mentioned = await NotifyMentions(comment.RawMarkdown, author, $"suggestion-comment:{comment.Id}",
            $"{author.UserName} mentioned you in a comment on \"{suggestion.Title}\".", path, cancellationToken);

        await NotifySubscribers(suggestion.Id, author.Id, mentioned, subscriber => new UserNotification
        {
            UserId = subscriber,
            DeduplicationKey = $"suggestion-comment:{comment.Id}:subscriber:{subscriber}",
            Type = UserNotificationType.SuggestionComment,
            Message = $"New comment on the suggestion \"{suggestion.Title}\".".Truncate(1000),
            TargetPath = path,
            BatchKey = $"suggestion-comments:{suggestion.Id}",
        }, cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task OnStatusChanged(Suggestion suggestion, SuggestionStatus oldStatus, User actor,
        CancellationToken cancellationToken)
    {
        var message = $"**Suggestion status changed** {oldStatus.GetDisplayName()} → " +
            $"{suggestion.Status.GetDisplayName()}: {EscapeForDiscord(suggestion.Title)}\n" +
            SuggestionUrl(suggestion);

        if (!string.IsNullOrWhiteSpace(suggestion.ResponseMarkdown))
            message += "\n> " + EscapeForDiscord(CreateExcerpt(suggestion.ResponseMarkdown));

        SendDiscord(EventsHook, message);

        await NotifySubscribers(suggestion.Id, actor.Id, [], subscriber => new UserNotification
        {
            UserId = subscriber,
            DeduplicationKey = $"suggestion-status:{suggestion.Id}:{suggestion.Status}:{subscriber}:" +
                DateTime.UtcNow.Ticks,
            Type = UserNotificationType.SuggestionStatusChanged,
            Message = $"The suggestion \"{suggestion.Title}\" is now {suggestion.Status.GetDisplayName()}."
                .Truncate(1000),
            TargetPath = RelativePath(suggestion),
        }, cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
    }

    private static string RelativePath(Suggestion suggestion)
    {
        // The main site redirects this to the suggestions domain when one is configured
        return "/suggestions/" + SuggestionRoutes.Suggestion(suggestion.Id, suggestion.Slug);
    }

    private string SuggestionUrl(Suggestion suggestion)
    {
        return configuration.GetSuggestionsBaseUrl() + SuggestionRoutes.Suggestion(suggestion.Id, suggestion.Slug);
    }

    private void SendDiscord(string hook, string message)
    {
        // Don't create pointless jobs if not configured
        if (string.IsNullOrWhiteSpace(configuration[$"Discord:{hook}"]))
            return;

        jobClient.Enqueue<SendDiscordWebhookMessageJob>(job => job.Execute(hook, message, CancellationToken.None));
    }

    /// <returns>IDs of the users that were notified</returns>
    private async Task<HashSet<long>> NotifyMentions(string markdown, User author, string deduplicationPrefix,
        string message, string path, CancellationToken cancellationToken)
    {
        var notified = new HashSet<long>();

        var names = Usernames.MentionPattern.Matches(markdown).Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(AppInfo.MaxSuggestionMentionsPerMessage).ToList();

        if (names.Count < 1)
            return notified;

        var users = await database.Users.AsNoTracking().Where(user => names.Contains(user.UserName))
            .Select(user => new { user.Id, user.UserName }).ToListAsync(cancellationToken);

        foreach (var user in users)
        {
            // Skip ambiguous names and self-mentions
            if (user.Id == author.Id || users.Count(other => other.UserName == user.UserName) != 1)
                continue;

            await database.UserNotifications.AddAsync(new UserNotification
            {
                UserId = user.Id,
                DeduplicationKey = $"{deduplicationPrefix}:mention:{user.Id}",
                Type = UserNotificationType.SuggestionMention,
                Message = message.Truncate(1000),
                TargetPath = path,
            }, cancellationToken);

            notified.Add(user.Id);
        }

        return notified;
    }

    private async Task NotifySubscribers(long suggestionId, long actorId, HashSet<long> alreadyNotified,
        Func<long, UserNotification> create, CancellationToken cancellationToken)
    {
        var subscribers = await database.SuggestionSubscriptions.AsNoTracking()
            .Where(s => s.SuggestionId == suggestionId && s.UserId != actorId).Select(s => s.UserId)
            .ToListAsync(cancellationToken);

        foreach (var subscriber in subscribers.Where(s => !alreadyNotified.Contains(s)))
            await database.UserNotifications.AddAsync(create(subscriber), cancellationToken);
    }
}
