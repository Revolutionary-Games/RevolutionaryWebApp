namespace RevolutionaryWebApp.Server.Services.Suggestions;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Jobs.Suggestions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Models.Suggestions;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Suggestions;

/// <summary>
///   All write operations of the suggestions feature. Used by both the server rendered HTML form endpoints and the
///   JSON API so that permissions, validation, daily limits and contribution budget are handled the same way.
/// </summary>
public class SuggestionService
{
    /// <summary>
    ///   Votes and comments within this time count as recent activity for trending calculation
    /// </summary>
    public static readonly TimeSpan TrendingActivityWindow = TimeSpan.FromDays(14);

    private readonly NotificationsEnabledDb database;
    private readonly SuggestionDailyLimits dailyLimits;
    private readonly SuggestionPageCache pageCache;
    private readonly IBackgroundJobClient jobClient;
    private readonly SuggestionNotifier notifier;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<SuggestionService> logger;

    public SuggestionService(NotificationsEnabledDb database, SuggestionDailyLimits dailyLimits,
        SuggestionPageCache pageCache, IBackgroundJobClient jobClient, SuggestionNotifier notifier,
        TimeProvider timeProvider, ILogger<SuggestionService> logger)
    {
        this.database = database;
        this.dailyLimits = dailyLimits;
        this.pageCache = pageCache;
        this.jobClient = jobClient;
        this.notifier = notifier;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    /// <summary>
    ///   True if the user can post, comment, vote and react. Restricted (and muted) users can't.
    /// </summary>
    public static bool CanParticipate(User? user)
    {
        return user != null && user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.User);
    }

    /// <summary>
    ///   True if the user can manage suggestions (status, responses, tags, editing others' content)
    /// </summary>
    public static bool CanManage(User? user)
    {
        return user != null && user.AccessCachedGroupsOrThrow().HasAccessLevel(GroupType.Developer);
    }

    public static bool CanView(Suggestion suggestion, User? user)
    {
        return suggestion.IsPubliclyVisible || (!suggestion.Deleted && CanManage(user));
    }

    public static bool CanVoteOn(SuggestionStatus status)
    {
        return !status.IsClosed();
    }

    /// <summary>
    ///   Calculates the trending score. Recent activity (votes and comments in the last two weeks) is divided by a
    ///   slowly growing age factor so that new popular suggestions rise to the top. The total vote count has a tiny
    ///   weight to order suggestions that have no recent activity. <see cref="UpdateTrendingScores"/> has an SQL
    ///   version of this formula.
    /// </summary>
    public static double CalculateTrendingScore(int recentVotes, int recentComments, int totalVotes, TimeSpan age)
    {
        var ageDays = Math.Max(age.TotalSeconds, 0) / 86400.0;
        return (recentVotes + 0.5 * recentComments + 0.01 * totalVotes) / Math.Sqrt(ageDays + 2.0);
    }

    /// <summary>
    ///   Gets the suggestion settings, creating the default settings if they don't exist yet
    /// </summary>
    public async Task<SuggestionSettings> GetSettings(CancellationToken cancellationToken)
    {
        var settings = await database.SuggestionSettings.FindAsync([SuggestionSettings.SingletonId],
            cancellationToken);

        if (settings != null)
            return settings;

        settings = new SuggestionSettings
        {
            Id = SuggestionSettings.SingletonId,
        };

        try
        {
            await database.SuggestionSettings.AddAsync(settings, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Created concurrently by another request
            database.Entry(settings).State = EntityState.Detached;
            settings = await database.SuggestionSettings.FindAsync([SuggestionSettings.SingletonId],
                cancellationToken) ?? throw new InvalidOperationException("Failed to create suggestion settings");
        }

        return settings;
    }

    public async Task<SuggestionOperationResult> CreateSuggestion(User user, string title, string markdown,
        IReadOnlyCollection<long> tagIds, CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to post suggestions");

        var validation = ValidateSuggestionText(ref title, ref markdown);
        if (validation != null)
            return validation;

        var (tags, tagError) = await LoadTags(tagIds, CanManage(user), cancellationToken);
        if (tagError != null)
            return tagError;

        if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
            return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

        if (!await dailyLimits.TryReserve(SuggestionLimitKind.Suggestion, user.Id, cancellationToken))
        {
            return SuggestionOperationResult.LimitReached(
                SuggestionDailyLimits.GetLimitReachedMessage(SuggestionLimitKind.Suggestion));
        }

        var now = GetCurrentTime();
        var suggestion = new Suggestion
        {
            Title = title,
            Slug = SuggestionRoutes.GenerateSlug(title),
            RawMarkdown = markdown,
            AuthorId = user.Id,
            CreatedAt = now,
            UpdatedAt = now,
            LastActivityAt = now,
        };

        foreach (var tag in tags)
            suggestion.Tags.Add(tag);

        suggestion.Subscriptions.Add(new SuggestionSubscription
        {
            UserId = user.Id,
            CreatedAt = now,
        });

        // Authors automatically vote for their own suggestions (this doesn't count towards the daily vote limit)
        suggestion.Votes.Add(new SuggestionVote
        {
            UserId = user.Id,
            CreatedAt = now,
        });
        suggestion.VoteCount = 1;
        suggestion.TrendingScore = CalculateTrendingScore(1, 0, 1, TimeSpan.Zero);

        try
        {
            await database.Suggestions.AddAsync(suggestion, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await dailyLimits.Release(SuggestionLimitKind.Suggestion, user.Id);
            throw;
        }

        await UserContributionBudget.Charge(database, user, AppInfo.SuggestionCreateContribution);
        await RunNotification(() => notifier.OnSuggestionCreated(suggestion, user, cancellationToken));

        await pageCache.InvalidateAll();
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.Suggestion, suggestion.Id);

        logger.LogInformation("New suggestion {Id} created by user {UserId}", suggestion.Id, user.Id);
        return SuggestionOperationResult.Ok(suggestion.Id);
    }

    public async Task<SuggestionOperationResult> EditSuggestion(User user, long suggestionId, string title,
        string markdown, CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to edit suggestions");

        var suggestion = await database.Suggestions.FindAsync([suggestionId], cancellationToken);
        if (suggestion == null || !CanView(suggestion, user))
            return SuggestionOperationResult.NotFound();

        var manager = CanManage(user);
        if (suggestion.AuthorId != user.Id && !manager)
            return SuggestionOperationResult.Forbidden("You can only edit your own suggestions");

        var validation = ValidateSuggestionText(ref title, ref markdown);
        if (validation != null)
            return validation;

        if (suggestion.Title == title && suggestion.RawMarkdown == markdown)
            return SuggestionOperationResult.Ok(suggestion.Id);

        if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
            return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

        var now = GetCurrentTime();
        suggestion.Title = title;
        suggestion.Slug = SuggestionRoutes.GenerateSlug(title);
        suggestion.RawMarkdown = markdown;
        suggestion.EditedAt = now;
        suggestion.EditedById = user.Id;
        suggestion.UpdatedAt = now;

        if (suggestion.AuthorId != user.Id)
        {
            await database.AdminActions.AddAsync(new AdminAction($"Edited suggestion {suggestion.Id}")
            {
                PerformedById = user.Id,
                TargetUserId = suggestion.AuthorId,
            }, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await UserContributionBudget.Charge(database, user, AppInfo.SuggestionEditContribution);

        await pageCache.InvalidateAll();
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.Suggestion, suggestion.Id);

        logger.LogInformation("Suggestion {Id} edited by user {UserId}", suggestion.Id, user.Id);
        return SuggestionOperationResult.Ok(suggestion.Id);
    }

    public async Task<SuggestionOperationResult> DeleteSuggestion(User user, long suggestionId,
        CancellationToken cancellationToken)
    {
        var suggestion = await database.Suggestions.FindAsync([suggestionId], cancellationToken);
        if (suggestion == null || !CanView(suggestion, user))
            return SuggestionOperationResult.NotFound();

        var manager = CanManage(user);
        if (!manager && (suggestion.AuthorId != user.Id || !CanParticipate(user)))
            return SuggestionOperationResult.Forbidden("You can only delete your own suggestions");

        suggestion.Deleted = true;
        suggestion.UpdatedAt = GetCurrentTime();

        if (suggestion.AuthorId != user.Id)
        {
            await database.AdminActions.AddAsync(new AdminAction($"Deleted suggestion {suggestion.Id}")
            {
                PerformedById = user.Id,
                TargetUserId = suggestion.AuthorId,
            }, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);

        await pageCache.InvalidateAll();
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.Suggestion, suggestion.Id);

        logger.LogInformation("Suggestion {Id} deleted by user {UserId}", suggestion.Id, user.Id);
        return SuggestionOperationResult.Ok(suggestion.Id);
    }

    /// <summary>
    ///   Adds or removes the user's vote on a suggestion
    /// </summary>
    public async Task<SuggestionOperationResult> ToggleVote(User user, long suggestionId,
        CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to vote");

        var suggestion = await database.Suggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == suggestionId,
            cancellationToken);
        if (suggestion == null || !CanView(suggestion, user))
            return SuggestionOperationResult.NotFound();

        var existing = await database.SuggestionVotes.FindAsync([suggestionId, user.Id], cancellationToken);

        if (existing != null)
        {
            database.SuggestionVotes.Remove(existing);
            await database.SaveChangesAsync(cancellationToken);

            return new SuggestionOperationResult(SuggestionOperationStatus.Success)
            {
                ResourceId = suggestionId,
                ToggledOn = false,
                Count = await RecountVotes(suggestionId, false),
            };
        }

        if (!CanVoteOn(suggestion.Status))
            return SuggestionOperationResult.Invalid("This suggestion is closed and can no longer be voted on");

        if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
            return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

        if (!await dailyLimits.TryReserve(SuggestionLimitKind.Vote, user.Id, cancellationToken))
        {
            return SuggestionOperationResult.LimitReached(
                SuggestionDailyLimits.GetLimitReachedMessage(SuggestionLimitKind.Vote));
        }

        var vote = new SuggestionVote
        {
            SuggestionId = suggestionId,
            UserId = user.Id,
            CreatedAt = GetCurrentTime(),
        };

        bool added;

        try
        {
            await database.SuggestionVotes.AddAsync(vote, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            added = true;
        }
        catch (DbUpdateException e)
        {
            // Most likely a concurrent request already added the vote
            logger.LogInformation(e, "Failed to add vote to suggestion {Id}, assuming it already exists",
                suggestionId);
            database.Entry(vote).State = EntityState.Detached;
            await dailyLimits.Release(SuggestionLimitKind.Vote, user.Id);
            added = false;
        }
        catch
        {
            await dailyLimits.Release(SuggestionLimitKind.Vote, user.Id);
            throw;
        }

        var count = await RecountVotes(suggestionId, added);

        if (added)
            await UserContributionBudget.Charge(database, user, AppInfo.SuggestionVoteContribution);

        return new SuggestionOperationResult(SuggestionOperationStatus.Success)
        {
            ResourceId = suggestionId,
            ToggledOn = true,
            Count = count,
        };
    }

    public async Task<SuggestionOperationResult> AddComment(User user, long suggestionId, string markdown,
        CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to comment");

        var suggestion = await database.Suggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == suggestionId,
            cancellationToken);
        if (suggestion == null || !CanView(suggestion, user))
            return SuggestionOperationResult.NotFound();

        if (suggestion.CommentsLocked && !CanManage(user))
            return SuggestionOperationResult.Forbidden("Comments on this suggestion have been locked");

        var validation = ValidateCommentText(ref markdown);
        if (validation != null)
            return validation;

        if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
            return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

        if (!await dailyLimits.TryReserve(SuggestionLimitKind.Comment, user.Id, cancellationToken))
        {
            return SuggestionOperationResult.LimitReached(
                SuggestionDailyLimits.GetLimitReachedMessage(SuggestionLimitKind.Comment));
        }

        var now = GetCurrentTime();
        var comment = new SuggestionComment
        {
            SuggestionId = suggestionId,
            AuthorId = user.Id,
            RawMarkdown = markdown,
            CreatedAt = now,
        };

        try
        {
            await database.SuggestionComments.AddAsync(comment, cancellationToken);

            // Commenting automatically subscribes to further comments
            if (!await database.SuggestionSubscriptions.AnyAsync(s => s.SuggestionId == suggestionId &&
                    s.UserId == user.Id, cancellationToken))
            {
                await database.SuggestionSubscriptions.AddAsync(new SuggestionSubscription
                {
                    SuggestionId = suggestionId,
                    UserId = user.Id,
                    CreatedAt = now,
                }, cancellationToken);
            }

            await database.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await dailyLimits.Release(SuggestionLimitKind.Comment, user.Id);
            throw;
        }

        await RecountComments(suggestionId, true);
        await RunNotification(() => notifier.OnCommentAdded(suggestion, comment, user, cancellationToken));
        await UserContributionBudget.Charge(database, user, AppInfo.SuggestionCommentContribution);

        // Comments only change the suggestion's own page. Clearing all cached pages for every comment would allow
        // a single user to keep the cache empty, so list pages show slightly outdated comment counts instead.
        await pageCache.InvalidateSuggestion(suggestionId);
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.SuggestionComment, comment.Id);

        logger.LogInformation("New comment {Id} on suggestion {SuggestionId} by user {UserId}", comment.Id,
            suggestionId, user.Id);
        return SuggestionOperationResult.Ok(comment.Id);
    }

    public async Task<SuggestionOperationResult> EditComment(User user, long commentId, string markdown,
        CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to edit comments");

        var comment = await database.SuggestionComments.Include(c => c.Suggestion)
            .FirstOrDefaultAsync(c => c.Id == commentId, cancellationToken);
        if (comment == null || !CanViewComment(comment, user))
            return SuggestionOperationResult.NotFound();

        if (comment.AuthorId != user.Id && !CanManage(user))
            return SuggestionOperationResult.Forbidden("You can only edit your own comments");

        var validation = ValidateCommentText(ref markdown);
        if (validation != null)
            return validation;

        if (comment.RawMarkdown == markdown)
            return SuggestionOperationResult.Ok(comment.Id);

        if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
            return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

        comment.RawMarkdown = markdown;
        comment.EditedAt = GetCurrentTime();
        comment.EditedById = user.Id;

        if (comment.AuthorId != user.Id)
        {
            await database.AdminActions.AddAsync(new AdminAction(
                $"Edited comment {comment.Id} on suggestion {comment.SuggestionId}")
            {
                PerformedById = user.Id,
                TargetUserId = comment.AuthorId,
            }, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await UserContributionBudget.Charge(database, user, AppInfo.SuggestionEditContribution);

        await pageCache.InvalidateSuggestion(comment.SuggestionId);
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.SuggestionComment, comment.Id);

        logger.LogInformation("Suggestion comment {Id} edited by user {UserId}", comment.Id, user.Id);
        return SuggestionOperationResult.Ok(comment.Id);
    }

    public async Task<SuggestionOperationResult> DeleteComment(User user, long commentId,
        CancellationToken cancellationToken)
    {
        var comment = await database.SuggestionComments.Include(c => c.Suggestion)
            .FirstOrDefaultAsync(c => c.Id == commentId, cancellationToken);
        if (comment == null || !CanViewComment(comment, user))
            return SuggestionOperationResult.NotFound();

        if (!CanManage(user) && (comment.AuthorId != user.Id || !CanParticipate(user)))
            return SuggestionOperationResult.Forbidden("You can only delete your own comments");

        comment.Deleted = true;

        if (comment.AuthorId != user.Id)
        {
            await database.AdminActions.AddAsync(new AdminAction(
                $"Deleted comment {comment.Id} on suggestion {comment.SuggestionId}")
            {
                PerformedById = user.Id,
                TargetUserId = comment.AuthorId,
            }, cancellationToken);
        }

        await database.SaveChangesAsync(cancellationToken);
        await RecountComments(comment.SuggestionId, false);

        await pageCache.InvalidateSuggestion(comment.SuggestionId);
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.SuggestionComment, comment.Id);

        logger.LogInformation("Suggestion comment {Id} deleted by user {UserId}", comment.Id, user.Id);
        return SuggestionOperationResult.Ok(comment.Id);
    }

    public async Task<SuggestionOperationResult> ToggleReaction(User user, long commentId, CommentReaction reaction,
        CancellationToken cancellationToken)
    {
        if (!CanParticipate(user))
            return SuggestionOperationResult.Forbidden("Your account is not allowed to react to comments");

        if (!Enum.IsDefined(reaction))
            return SuggestionOperationResult.Invalid("Unknown reaction");

        var comment = await database.SuggestionComments.AsNoTracking().Include(c => c.Suggestion)
            .FirstOrDefaultAsync(c => c.Id == commentId, cancellationToken);
        if (comment == null || !CanViewComment(comment, user))
            return SuggestionOperationResult.NotFound();

        var existing = await database.SuggestionCommentReactions.FindAsync([commentId, user.Id, reaction],
            cancellationToken);

        bool toggledOn;

        if (existing != null)
        {
            database.SuggestionCommentReactions.Remove(existing);
            await database.SaveChangesAsync(cancellationToken);
            toggledOn = false;
        }
        else
        {
            if (!await UserContributionBudget.CanContribute(database, user, cancellationToken))
                return SuggestionOperationResult.LimitReached(UserContributionBudget.LimitReachedMessage);

            var newReaction = new SuggestionCommentReaction
            {
                CommentId = commentId,
                UserId = user.Id,
                Reaction = reaction,
                CreatedAt = GetCurrentTime(),
            };

            try
            {
                await database.SuggestionCommentReactions.AddAsync(newReaction, cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await UserContributionBudget.Charge(database, user, AppInfo.SuggestionReactionContribution);
            }
            catch (DbUpdateException e)
            {
                logger.LogInformation(e, "Failed to add reaction to comment {Id}, assuming it already exists",
                    commentId);
                database.Entry(newReaction).State = EntityState.Detached;
            }

            toggledOn = true;
        }

        var count = await database.SuggestionCommentReactions.CountAsync(r => r.CommentId == commentId &&
            r.Reaction == reaction, cancellationToken);

        return new SuggestionOperationResult(SuggestionOperationStatus.Success)
        {
            ResourceId = commentId,
            ToggledOn = toggledOn,
            Count = count,
        };
    }

    /// <summary>
    ///   Subscribes or unsubscribes the user from notifications about a suggestion. Any logged-in user can
    ///   subscribe (this doesn't create content).
    /// </summary>
    public async Task<SuggestionOperationResult> ToggleSubscription(User user, long suggestionId,
        CancellationToken cancellationToken)
    {
        var suggestion = await database.Suggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == suggestionId,
            cancellationToken);
        if (suggestion == null || !CanView(suggestion, user))
            return SuggestionOperationResult.NotFound();

        var existing = await database.SuggestionSubscriptions.FindAsync([suggestionId, user.Id], cancellationToken);

        if (existing != null)
        {
            database.SuggestionSubscriptions.Remove(existing);
            await database.SaveChangesAsync(cancellationToken);
            return new SuggestionOperationResult(SuggestionOperationStatus.Success)
            {
                ResourceId = suggestionId,
                ToggledOn = false,
            };
        }

        var subscription = new SuggestionSubscription
        {
            SuggestionId = suggestionId,
            UserId = user.Id,
            CreatedAt = GetCurrentTime(),
        };

        try
        {
            await database.SuggestionSubscriptions.AddAsync(subscription, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Already subscribed by a concurrent request
            database.Entry(subscription).State = EntityState.Detached;
        }

        return new SuggestionOperationResult(SuggestionOperationStatus.Success)
        {
            ResourceId = suggestionId,
            ToggledOn = true,
        };
    }

    /// <summary>
    ///   Developer operation to set the status, official response, duplicate target and tags of a suggestion
    /// </summary>
    public async Task<SuggestionOperationResult> Manage(User user, long suggestionId,
        SuggestionManageRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage(user))
            return SuggestionOperationResult.Forbidden("Only developers can manage suggestions");

        if (!Enum.IsDefined(request.Status))
            return SuggestionOperationResult.Invalid("Unknown status");

        var suggestion = await database.Suggestions.Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.Id == suggestionId, cancellationToken);
        if (suggestion == null || suggestion.Deleted)
            return SuggestionOperationResult.NotFound();

        var response = string.IsNullOrWhiteSpace(request.ResponseMarkdown) ? null : request.ResponseMarkdown.Trim();
        if (response is { Length: > AppInfo.MaxSuggestionResponseLength })
            return SuggestionOperationResult.Invalid("Response is too long");

        long? duplicateOf = null;
        if (request.Status == SuggestionStatus.Duplicate)
        {
            if (request.DuplicateOfId == null)
                return SuggestionOperationResult.Invalid("The original suggestion needs to be specified");

            if (request.DuplicateOfId == suggestionId)
                return SuggestionOperationResult.Invalid("A suggestion can't be a duplicate of itself");

            var original = await database.Suggestions.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == request.DuplicateOfId, cancellationToken);

            if (original == null || original.Deleted)
                return SuggestionOperationResult.Invalid("The original suggestion doesn't exist");

            if (original.Status == SuggestionStatus.Duplicate)
            {
                return SuggestionOperationResult.Invalid(
                    $"Suggestion {original.Id} is itself a duplicate, please select its original instead");
            }

            duplicateOf = original.Id;
        }

        var (tags, tagError) = await LoadTags(request.TagIds, true, cancellationToken);
        if (tagError != null)
            return tagError;

        var changes = new List<string>();

        var oldStatus = suggestion.Status;
        var statusChanged = suggestion.Status != request.Status;
        if (statusChanged)
        {
            changes.Add($"status {suggestion.Status} -> {request.Status}");
            suggestion.Status = request.Status;
        }

        var becameDuplicate = suggestion.DuplicateOfId != duplicateOf && duplicateOf != null;
        if (suggestion.DuplicateOfId != duplicateOf)
        {
            changes.Add($"duplicate of {duplicateOf?.ToString() ?? "none"}");
            suggestion.DuplicateOfId = duplicateOf;
        }

        var responseChanged = suggestion.ResponseMarkdown != response;
        if (responseChanged)
        {
            changes.Add("response");
            suggestion.ResponseMarkdown = response;
        }

        // The responder is updated whenever the response text changes or the status is changed with a response
        if (responseChanged || (statusChanged && response != null))
        {
            suggestion.RespondedById = response != null ? user.Id : null;
            suggestion.RespondedAt = response != null ? GetCurrentTime() : null;
            suggestion.ImportedResponderName = null;
        }

        if (suggestion.CommentsLocked != request.CommentsLocked)
        {
            changes.Add(request.CommentsLocked ? "comments locked" : "comments unlocked");
            suggestion.CommentsLocked = request.CommentsLocked;
        }

        var oldTagIds = suggestion.Tags.Select(t => t.Id).Order().ToList();
        var newTagIds = tags.Select(t => t.Id).Order().ToList();
        if (!oldTagIds.SequenceEqual(newTagIds))
        {
            changes.Add($"tags [{string.Join(", ", newTagIds)}]");
            suggestion.Tags.Clear();
            foreach (var tag in tags)
                suggestion.Tags.Add(tag);
        }

        if (changes.Count < 1)
            return SuggestionOperationResult.Ok(suggestion.Id);

        suggestion.UpdatedAt = GetCurrentTime();

        var description = string.Join("; ", changes);
        await database.AdminActions.AddAsync(new AdminAction($"Managed suggestion {suggestion.Id}", description)
        {
            PerformedById = user.Id,
            TargetUserId = suggestion.AuthorId,
        }, cancellationToken);

        await database.SaveChangesAsync(cancellationToken);

        if (becameDuplicate)
            await MergeVotesIntoOriginal(suggestion.Id, duplicateOf!.Value, cancellationToken);

        if (statusChanged)
            await RunNotification(() => notifier.OnStatusChanged(suggestion, oldStatus, user, cancellationToken));

        await pageCache.InvalidateAll();
        QueueMediaUsageUpdate(MediaFileUsage.UsageType.Suggestion, suggestion.Id);

        logger.LogInformation("Suggestion {Id} managed by user {UserId}: {Description}", suggestion.Id, user.Id,
            description);
        return SuggestionOperationResult.Ok(suggestion.Id);
    }

    /// <summary>
    ///   Recalculates the trending scores of all suggestions (see <see cref="CalculateTrendingScore"/>)
    /// </summary>
    public async Task UpdateTrendingScores(CancellationToken cancellationToken)
    {
        var now = GetCurrentTime();
        var cutoff = now - TrendingActivityWindow;

        // Keep this formula in sync with CalculateTrendingScore
        await database.Database.ExecuteSqlAsync($"""
                                                 UPDATE suggestions AS s SET trending_score =
                                                     ((SELECT COUNT(*) FROM suggestion_votes AS v
                                                       WHERE v.suggestion_id = s.id AND v.created_at >= {cutoff}) +
                                                      0.5 * (SELECT COUNT(*) FROM suggestion_comments AS c
                                                             WHERE c.suggestion_id = s.id AND
                                                                 c.created_at >= {cutoff} AND
                                                                 NOT c.deleted AND NOT c.hidden) +
                                                      0.01 * (s.vote_count + s.imported_vote_count)) /
                                                     SQRT(GREATEST(EXTRACT(EPOCH FROM ({now} - s.created_at)), 0) /
                                                          86400.0 + 2.0)
                                                 WHERE NOT s.deleted
                                                 """, cancellationToken);
    }

    private static SuggestionOperationResult? ValidateSuggestionText(ref string title, ref string markdown)
    {
        title = title.Trim();
        markdown = markdown.Trim();

        if (title.Length < AppInfo.MinSuggestionTitleLength)
        {
            return SuggestionOperationResult.Invalid(
                $"Title must be at least {AppInfo.MinSuggestionTitleLength} characters long");
        }

        if (title.Length > AppInfo.MaxSuggestionTitleLength)
        {
            return SuggestionOperationResult.Invalid(
                $"Title can be at most {AppInfo.MaxSuggestionTitleLength} characters long");
        }

        if (markdown.Length > AppInfo.MaxSuggestionTextLength)
        {
            return SuggestionOperationResult.Invalid(
                $"Description can be at most {AppInfo.MaxSuggestionTextLength} characters long");
        }

        return null;
    }

    private static SuggestionOperationResult? ValidateCommentText(ref string markdown)
    {
        markdown = markdown.Trim();

        if (markdown.Length < 1)
            return SuggestionOperationResult.Invalid("Comment can't be empty");

        if (markdown.Length > AppInfo.MaxSuggestionCommentLength)
        {
            return SuggestionOperationResult.Invalid(
                $"Comment can be at most {AppInfo.MaxSuggestionCommentLength} characters long");
        }

        return null;
    }

    private static bool CanViewComment(SuggestionComment comment, User? user)
    {
        return CanView(comment.Suggestion, user) && (comment.IsPubliclyVisible || (!comment.Deleted &&
            CanManage(user)));
    }

    private DateTime GetCurrentTime()
    {
        return timeProvider.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    ///   Runs a notification step. The action has already succeeded at this point, so notification problems are
    ///   only logged.
    /// </summary>
    private async Task RunNotification(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Failed to send suggestion notifications");
        }
    }

    private void QueueMediaUsageUpdate(MediaFileUsage.UsageType type, long resourceId)
    {
        jobClient.Enqueue<UpdateSuggestionMediaUsageJob>(job =>
            job.Execute(type, resourceId, CancellationToken.None));
    }

    private async Task<(List<SuggestionTag> Tags, SuggestionOperationResult? Error)> LoadTags(
        IReadOnlyCollection<long> tagIds, bool allowAllTags, CancellationToken cancellationToken)
    {
        var wanted = tagIds.Distinct().ToList();

        if (wanted.Count > AppInfo.MaxSuggestionTagsPerSuggestion)
            return ([], SuggestionOperationResult.Invalid("Too many tags selected"));

        if (wanted.Count == 0)
            return ([], null);

        var tags = await database.SuggestionTags.Where(t => wanted.Contains(t.Id)).ToListAsync(cancellationToken);

        if (tags.Count != wanted.Count)
            return ([], SuggestionOperationResult.Invalid("Unknown tag selected"));

        if (!allowAllTags && tags.Any(t => !t.UserSelectable || t.IsPrivate))
            return ([], SuggestionOperationResult.Invalid("Selected tag can only be set by developers"));

        return (tags, null);
    }

    private async Task<int> RecountVotes(long suggestionId, bool activity)
    {
        var query = database.Suggestions.Where(s => s.Id == suggestionId);

        if (activity)
        {
            var now = GetCurrentTime();
            await query.ExecuteUpdateAsync(update => update
                .SetProperty(s => s.VoteCount, s => s.Votes.Count)
                .SetProperty(s => s.LastActivityAt, now));
        }
        else
        {
            await query.ExecuteUpdateAsync(update => update.SetProperty(s => s.VoteCount, s => s.Votes.Count));
        }

        return await query.Select(s => s.VoteCount + s.ImportedVoteCount).SingleAsync();
    }

    private async Task RecountComments(long suggestionId, bool activity)
    {
        var query = database.Suggestions.Where(s => s.Id == suggestionId);

        if (activity)
        {
            var now = GetCurrentTime();
            await query.ExecuteUpdateAsync(update => update
                .SetProperty(s => s.CommentCount, s => s.Comments.Count(c => !c.Deleted && !c.Hidden))
                .SetProperty(s => s.LastActivityAt, now));
        }
        else
        {
            await query.ExecuteUpdateAsync(update => update.SetProperty(s => s.CommentCount,
                s => s.Comments.Count(c => !c.Deleted && !c.Hidden)));
        }
    }

    /// <summary>
    ///   When a suggestion is marked as a duplicate, its voters are counted as voters of the original
    /// </summary>
    private async Task MergeVotesIntoOriginal(long duplicateId, long originalId,
        CancellationToken cancellationToken)
    {
        var duplicateVotes = await database.SuggestionVotes.AsNoTracking()
            .Where(v => v.SuggestionId == duplicateId).ToListAsync(cancellationToken);

        var existingVoters = await database.SuggestionVotes.Where(v => v.SuggestionId == originalId)
            .Select(v => v.UserId).ToListAsync(cancellationToken);
        var existing = existingVoters.ToHashSet();

        var toAdd = duplicateVotes.Where(v => !existing.Contains(v.UserId)).Select(v => new SuggestionVote
        {
            SuggestionId = originalId,
            UserId = v.UserId,
            CreatedAt = v.CreatedAt,
        }).ToList();

        if (toAdd.Count > 0)
        {
            await database.SuggestionVotes.AddRangeAsync(toAdd, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
        }

        // Imported votes (from old site accounts that couldn't be matched) are moved rather than copied as there's
        // no way to know if they overlap, and moving makes sure they are not counted multiple times if the
        // duplicate status is changed back and forth
        var importedVotes = await database.Suggestions.Where(s => s.Id == duplicateId)
            .Select(s => s.ImportedVoteCount).SingleAsync(cancellationToken);

        if (importedVotes > 0)
        {
            await database.Suggestions.Where(s => s.Id == duplicateId).ExecuteUpdateAsync(
                update => update.SetProperty(s => s.ImportedVoteCount, 0), cancellationToken);
            await database.Suggestions.Where(s => s.Id == originalId).ExecuteUpdateAsync(
                update => update.SetProperty(s => s.ImportedVoteCount, s => s.ImportedVoteCount + importedVotes),
                cancellationToken);
        }

        await RecountVotes(originalId, false);

        logger.LogInformation(
            "Merged {Count} votes (and {Imported} imported votes) from duplicate suggestion {Duplicate} into " +
            "{Original}", toAdd.Count, importedVotes, duplicateId, originalId);
    }
}
