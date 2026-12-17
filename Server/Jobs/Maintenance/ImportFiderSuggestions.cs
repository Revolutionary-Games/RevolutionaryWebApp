namespace RevolutionaryWebApp.Server.Jobs.Maintenance;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevCenterCommunication.Utilities;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Models;
using Models.Pages;
using Models.Suggestions;
using Services;
using Services.FiderImport;
using Services.Suggestions;
using Shared;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Shared.Utilities;
using SharedBase.Utilities;

/// <summary>
///   Imports suggestions from the old Fider based suggestions site. Reads a plain-text PostgreSQL dump of the Fider
///   database from <c>temp/fider-import</c>. Users are matched by email; content by users that can't be matched is
///   imported without an author and starts with a notice naming the original poster. Suggestion numbers are
///   preserved so that old links can be redirected. Already imported suggestions (same number) are skipped, so this
///   can be re-run.
/// </summary>
[DisableConcurrentExecution(3600)]
public class ImportFiderSuggestions : MaintenanceJobBase
{
    private const string ImportFolder = "fider-import";
    private const string MediaNamePrefix = "fider-";

    private readonly ILocalTempFileLocks tempFileLocks;
    private readonly IBackgroundJobClient jobClient;
    private readonly IUploadFileStorage fileStorage;
    private readonly SuggestionService suggestionService;

    public ImportFiderSuggestions(ILogger<ImportFiderSuggestions> logger, ApplicationDbContext operationDb,
        NotificationsEnabledDb operationStatusDb, ILocalTempFileLocks tempFileLocks, IBackgroundJobClient jobClient,
        IUploadFileStorage fileStorage, SuggestionService suggestionService) : base(logger, operationDb,
        operationStatusDb)
    {
        this.tempFileLocks = tempFileLocks;
        this.jobClient = jobClient;
        this.fileStorage = fileStorage;
        this.suggestionService = suggestionService;
    }

    protected override async Task RunOperation(ExecutedMaintenanceOperation operationData,
        CancellationToken cancellationToken)
    {
        var folder = tempFileLocks.GetTempFilePath(ImportFolder);

        using var folderLock = await tempFileLocks.LockAsync(folder, cancellationToken);

        var dumpFile = FindDumpFile(folder);
        if (dumpFile == null)
        {
            Logger.LogWarning("Could not find a single Fider database dump (.dump / .sql) in {Folder}", folder);
            operationData.Failed = true;
            operationData.ExtendedDescription = $"Could not find a single Fider database dump in {ImportFolder}";
            return;
        }

        Logger.LogInformation("Reading Fider dump from {DumpFile}", dumpFile);
        var dump = await FiderDump.Load(dumpFile, cancellationToken);

        Logger.LogInformation(
            "Fider dump has {Posts} posts, {Comments} comments, {Votes} votes, {Users} users and {Tags} tags",
            dump.Posts.Count, dump.Comments.Count, dump.Votes.Count, dump.Users.Count, dump.Tags.Count);

        var stats = new ImportStats();
        var userMap = await MatchUsers(dump, cancellationToken);
        stats.MatchedUsers = userMap.Count;

        var tagMap = await ImportTags(dump, cancellationToken);
        await ImportWelcomeMessage(dump, cancellationToken);

        var existingIds = (await Database.Suggestions.Select(s => s.Id).ToListAsync(cancellationToken))
            .ToHashSet();

        var postNumbers = dump.Posts.ToDictionary(p => p.Id, p => p.Number);
        var commentsByPost = dump.Comments.ToLookup(c => c.PostId);
        var votesByPost = dump.Votes.ToLookup(v => v.PostId);
        var tagsByPost = dump.PostTags.ToLookup(t => t.PostId);
        var subscriptionsByPost = dump.Subscriptions.ToLookup(s => s.PostId);
        var reactionsByComment = dump.Reactions.ToLookup(r => r.CommentId);
        var postAttachments = dump.Attachments.Where(a => a is { PostId: not null, CommentId: null })
            .ToLookup(a => a.PostId!.Value, a => a.BlobKey);
        var commentAttachments = dump.Attachments.Where(a => a.CommentId != null)
            .ToLookup(a => a.CommentId!.Value, a => a.BlobKey);

        var uploadsFolder = await Database.MediaFolders.FindAsync([MediaFolder.UserUploadsId], cancellationToken) ??
            throw new InvalidOperationException("User uploads media folder doesn't exist");

        foreach (var post in dump.Posts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (existingIds.Contains(post.Number))
            {
                ++stats.SkippedPosts;
                continue;
            }

            await ImportPost(post, dump, userMap, tagMap, uploadsFolder, commentsByPost[post.Id].ToList(),
                votesByPost[post.Id].ToList(), tagsByPost[post.Id].ToList(), subscriptionsByPost[post.Id].ToList(),
                reactionsByComment, postAttachments[post.Id].ToList(), commentAttachments, stats,
                cancellationToken);
        }

        // Duplicates are linked after everything exists, as an original can have a bigger number
        foreach (var post in dump.Posts.Where(p => p.OriginalId != null && !existingIds.Contains(p.Number)))
        {
            if (!postNumbers.TryGetValue(post.OriginalId!.Value, out var originalNumber))
            {
                Logger.LogWarning("Fider post {Number} is a duplicate of unknown post id {Id}", post.Number,
                    post.OriginalId);
                continue;
            }

            await Database.Suggestions.Where(s => s.Id == post.Number).ExecuteUpdateAsync(update =>
                update.SetProperty(s => s.DuplicateOfId, originalNumber), cancellationToken);
        }

        // Make sure new suggestions don't conflict with the imported numbers
        await Database.Database.ExecuteSqlRawAsync(
            "SELECT setval(pg_get_serial_sequence('suggestions', 'id'), " +
            "GREATEST((SELECT MAX(id) FROM suggestions), 1))", cancellationToken);

        await suggestionService.UpdateTrendingScores(cancellationToken);

        var summary = $"Imported {stats.ImportedPosts} suggestions ({stats.SkippedPosts} already existed), " +
            $"{stats.ImportedComments} comments, {stats.ImportedVotes} votes ({stats.UnmatchedVotes} from unmatched " +
            $"users, {stats.DuplicateVotes} duplicates dropped), {stats.ImportedReactions} reactions " +
            $"({stats.DroppedReactions} dropped), " +
            $"{stats.ImportedSubscriptions} subscriptions ({stats.DroppedSubscriptions} dropped), " +
            $"{stats.UploadedImages} images. Matched {stats.MatchedUsers} of {dump.Users.Count} users.";

        Logger.LogInformation("Fider import finished: {Summary}", summary);
        operationData.ExtendedDescription = summary.Truncate(AppInfo.MaxLogEntryExtraInfoLength);
    }

    private static string? FindDumpFile(string folder)
    {
        if (!Directory.Exists(folder))
            return null;

        var candidates = Directory.EnumerateFiles(folder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dump" or ".sql").ToList();

        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static string FixColor(string color)
    {
        var trimmed = color.Trim().TrimStart('#');
        return trimmed.Length == 6 && trimmed.All(Uri.IsHexDigit) ? trimmed.ToUpperInvariant() : "808080";
    }

    private static string MediaNameForBlob(FiderBlob blob)
    {
        var fileName = Path.GetFileName(blob.Key);
        var safe = new string(fileName.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_')
            .ToArray());

        // Old files can have uppercase extensions, the media system expects lowercase
        var extension = Path.GetExtension(safe).ToLowerInvariant();
        safe = Path.ChangeExtension(safe, extension);

        var name = MediaNamePrefix + safe;
        if (name.Length <= 100)
            return name;

        // Keep the extension when shortening
        return name[..(100 - extension.Length)] + extension;
    }

    /// <summary>
    ///   Matches Fider users to existing users by email
    /// </summary>
    /// <returns>Mapping from Fider user ID to our user ID</returns>
    private async Task<Dictionary<long, long>> MatchUsers(FiderDump dump, CancellationToken cancellationToken)
    {
        var byEmail = dump.Users.Values.Where(u => u.Email.Contains('@'))
            .GroupBy(u => Normalization.NormalizeEmail(u.Email))
            .ToDictionary(g => g.Key, g => g.Select(u => u.Id).ToList());

        // Not all users have the normalized email set yet, so also match on the plain (lowercase) email
        var normalizedEmails = byEmail.Keys.ToList();
        var plainEmails = dump.Users.Values.Where(u => u.Email.Contains('@'))
            .Select(u => u.Email.Trim().ToLowerInvariant()).Distinct().ToList();

        var users = await Database.Users.AsNoTracking().Where(u =>
                (u.NormalizedEmail != null && normalizedEmails.Contains(u.NormalizedEmail)) ||
                plainEmails.Contains(u.Email.ToLower()))
            .Select(u => new { u.Id, u.Email, u.NormalizedEmail }).ToListAsync(cancellationToken);

        var result = new Dictionary<long, long>();
        foreach (var user in users)
        {
            var normalized = user.NormalizedEmail ?? Normalization.NormalizeEmail(user.Email);
            if (!byEmail.TryGetValue(normalized, out var fiderIds))
                continue;

            foreach (var fiderId in fiderIds)
                result[fiderId] = user.Id;
        }

        Logger.LogInformation("Matched {Count} Fider users to existing users by email", result.Count);
        return result;
    }

    /// <summary>
    ///   Uses the Fider welcome message as the sidebar text, if the sidebar text hasn't been configured yet
    /// </summary>
    private async Task ImportWelcomeMessage(FiderDump dump, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(dump.WelcomeMessage))
            return;

        var settings = await suggestionService.GetSettings(cancellationToken);
        if (!string.IsNullOrWhiteSpace(settings.SidebarMarkdown))
            return;

        // The settings come from the service's database context, so update through it
        await Database.SuggestionSettings.Where(s => s.Id == settings.Id).ExecuteUpdateAsync(update => update
            .SetProperty(s => s.SidebarMarkdown, dump.WelcomeMessage.Trim().Truncate(
                AppInfo.MaxSuggestionSettingsTextLength)), cancellationToken);

        Logger.LogInformation("Imported Fider welcome message as the suggestions sidebar text");
    }

    /// <summary>
    ///   Creates missing tags (matched by slug)
    /// </summary>
    /// <returns>Mapping from Fider tag ID to our tag</returns>
    private async Task<Dictionary<long, SuggestionTag>> ImportTags(FiderDump dump,
        CancellationToken cancellationToken)
    {
        var existing = await Database.SuggestionTags.ToListAsync(cancellationToken);
        var result = new Dictionary<long, SuggestionTag>();
        int order = existing.Count > 0 ? existing.Max(t => t.SortOrder) + 1 : 0;

        foreach (var fiderTag in dump.Tags.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var slug = SuggestionRoutes.GenerateSlug(fiderTag.Slug.Length > 0 ? fiderTag.Slug : fiderTag.Name);
            var tag = existing.FirstOrDefault(t => t.Slug == slug ||
                string.Equals(t.Name, fiderTag.Name, StringComparison.OrdinalIgnoreCase));

            if (tag == null)
            {
                tag = new SuggestionTag
                {
                    Name = fiderTag.Name.Truncate(AppInfo.MaxSuggestionTagNameLength),
                    Slug = slug.Truncate(AppInfo.MaxSuggestionTagNameLength),
                    Color = FixColor(fiderTag.Color),
                    SortOrder = order++,
                    UserSelectable = fiderTag.IsPublic,
                    IsPrivate = !fiderTag.IsPublic,
                };

                await Database.SuggestionTags.AddAsync(tag, cancellationToken);
                existing.Add(tag);
                Logger.LogInformation("Creating suggestion tag {Name}", tag.Name);
            }

            result[fiderTag.Id] = tag;
        }

        await Database.SaveChangesAsync(cancellationToken);
        return result;
    }

    private async Task ImportPost(FiderPost post, FiderDump dump, Dictionary<long, long> userMap,
        Dictionary<long, SuggestionTag> tagMap, MediaFolder uploadsFolder, List<FiderComment> comments,
        List<FiderVote> votes, List<FiderPostTag> postTags, List<FiderSubscription> subscriptions,
        ILookup<long, FiderReaction> reactionsByComment, List<string> attachments,
        ILookup<long, string> commentAttachments, ImportStats stats, CancellationToken cancellationToken)
    {
        var status = FiderDump.MapStatus(post.Status);

        var (authorId, authorName) = MapAuthor(post.UserId, dump, userMap);

        // Upload images first so that the converted text can reference them
        var imageKeys = attachments.Concat(FiderImportText.FindInlineImages(post.Description))
            .Concat(comments.SelectMany(c =>
                commentAttachments[c.Id].Concat(FiderImportText.FindInlineImages(c.Content))))
            .ToHashSet();
        var mediaLinks = await UploadImages(imageKeys, dump, uploadsFolder, stats, cancellationToken);

        var description = FiderImportText.ConvertImages(post.Description, attachments, mediaLinks);
        if (authorId == null)
            description = FiderImportText.WithImportedAuthorNotice(authorName, description);

        if (description.Length > AppInfo.MaxSuggestionTextLength)
        {
            Logger.LogWarning("Fider post {Number} description is too long, truncating", post.Number);
            description = description.Truncate(AppInfo.MaxSuggestionTextLength);
        }

        var title = post.Title.Trim().Truncate(AppInfo.MaxSuggestionTitleLength);

        var suggestion = new Suggestion
        {
            Id = post.Number,
            Title = title,
            Slug = SuggestionRoutes.GenerateSlug(post.Slug.Length > 0 ? post.Slug : title),
            RawMarkdown = description,
            AuthorId = authorId,
            ImportedAuthorName = authorId == null ? authorName.Truncate(
                AppInfo.MaxSuggestionImportedAuthorNameLength) : null,
            Status = status ?? SuggestionStatus.Open,
            Deleted = status == null,
            CreatedAt = post.CreatedAt,
            UpdatedAt = post.CreatedAt,
        };

        if (!string.IsNullOrWhiteSpace(post.Response))
        {
            var (responderId, responderName) = MapAuthor(post.ResponseUserId, dump, userMap);
            suggestion.ResponseMarkdown = post.Response.Trim().Truncate(AppInfo.MaxSuggestionResponseLength);
            suggestion.RespondedById = responderId;
            suggestion.ImportedResponderName = responderId == null ?
                responderName.Truncate(AppInfo.MaxSuggestionImportedAuthorNameLength) :
                null;
            suggestion.RespondedAt = post.ResponseDate ?? post.CreatedAt;
        }

        foreach (var postTag in postTags)
        {
            if (tagMap.TryGetValue(postTag.TagId, out var tag) && suggestion.Tags.All(t => t != tag))
                suggestion.Tags.Add(tag);
        }

        // Votes
        var latestActivity = post.CreatedAt;
        var votedUsers = new HashSet<long>();
        foreach (var vote in votes)
        {
            if (userMap.TryGetValue(vote.UserId, out var userId))
            {
                // Multiple old accounts can map to the same user, only one vote per user is kept
                if (!votedUsers.Add(userId))
                {
                    ++stats.DuplicateVotes;
                    continue;
                }

                suggestion.Votes.Add(new SuggestionVote
                {
                    UserId = userId,
                    CreatedAt = vote.CreatedAt,
                });
                ++stats.ImportedVotes;
            }
            else
            {
                ++suggestion.ImportedVoteCount;
                ++stats.UnmatchedVotes;
            }

            if (vote.CreatedAt > latestActivity)
                latestActivity = vote.CreatedAt;
        }

        suggestion.VoteCount = suggestion.Votes.Count;

        // Subscriptions
        var subscribedUsers = new HashSet<long>();
        foreach (var subscription in subscriptions.Where(s => s.Subscribed))
        {
            if (userMap.TryGetValue(subscription.UserId, out var userId) && subscribedUsers.Add(userId))
            {
                suggestion.Subscriptions.Add(new SuggestionSubscription
                {
                    UserId = userId,
                    CreatedAt = post.CreatedAt,
                });
                ++stats.ImportedSubscriptions;
            }
            else
            {
                ++stats.DroppedSubscriptions;
            }
        }

        // Comments in natural order
        var importedComments = new List<SuggestionComment>();
        foreach (var fiderComment in comments.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id))
        {
            var (commentAuthorId, commentAuthorName) = MapAuthor(fiderComment.UserId, dump, userMap);

            var content = FiderImportText.ConvertImages(fiderComment.Content, commentAttachments[fiderComment.Id],
                mediaLinks);
            if (commentAuthorId == null)
                content = FiderImportText.WithImportedAuthorNotice(commentAuthorName, content);

            var comment = new SuggestionComment
            {
                AuthorId = commentAuthorId,
                ImportedAuthorName = commentAuthorId == null ?
                    commentAuthorName.Truncate(AppInfo.MaxSuggestionImportedAuthorNameLength) :
                    null,
                RawMarkdown = content.Truncate(AppInfo.MaxSuggestionCommentLength),
                CreatedAt = fiderComment.CreatedAt,
                EditedAt = fiderComment.EditedAt,
                Deleted = fiderComment.DeletedAt != null,
            };

            var reacted = new HashSet<(long, CommentReaction)>();
            foreach (var fiderReaction in reactionsByComment[fiderComment.Id])
            {
                var reaction = CommentReactionExtensions.FromEmoji(fiderReaction.Emoji);

                if (reaction != null && userMap.TryGetValue(fiderReaction.UserId, out var userId) &&
                    reacted.Add((userId, reaction.Value)))
                {
                    comment.Reactions.Add(new SuggestionCommentReaction
                    {
                        UserId = userId,
                        Reaction = reaction.Value,
                        CreatedAt = fiderReaction.CreatedAt,
                    });
                    ++stats.ImportedReactions;
                }
                else
                {
                    ++stats.DroppedReactions;
                }
            }

            if (!comment.Deleted && fiderComment.CreatedAt > latestActivity)
                latestActivity = fiderComment.CreatedAt;

            importedComments.Add(comment);
            suggestion.Comments.Add(comment);
            ++stats.ImportedComments;
        }

        suggestion.CommentCount = importedComments.Count(c => !c.Deleted);
        suggestion.LastActivityAt = latestActivity;

        await Database.Suggestions.AddAsync(suggestion, cancellationToken);
        await Database.SaveChangesAsync(cancellationToken);

        // Record image usages so that the images are not considered orphaned
        await AddMediaUsages(MediaFileUsage.UsageType.Suggestion, suggestion.Id, suggestion.RawMarkdown,
            cancellationToken);
        foreach (var comment in importedComments)
        {
            await AddMediaUsages(MediaFileUsage.UsageType.SuggestionComment, comment.Id, comment.RawMarkdown,
                cancellationToken);
        }

        await Database.SaveChangesAsync(cancellationToken);

        // Keep the change tracker small, but the shared tags need to stay tracked as unchanged
        Database.ChangeTracker.Clear();
        Database.SuggestionTags.AttachRange(tagMap.Values.Distinct());
        ++stats.ImportedPosts;
    }

    private (long? UserId, string Name) MapAuthor(long? fiderUserId, FiderDump dump, Dictionary<long, long> userMap)
    {
        if (fiderUserId == null)
            return (null, string.Empty);

        if (userMap.TryGetValue(fiderUserId.Value, out var userId))
            return (userId, string.Empty);

        return (null, dump.Users.TryGetValue(fiderUserId.Value, out var user) ? user.Name : string.Empty);
    }

    private async Task AddMediaUsages(MediaFileUsage.UsageType type, long resourceId, string markdown,
        CancellationToken cancellationToken)
    {
        var guids = MediaLinkParser.FindDestinations(markdown).Select(l => Guid.TryParse(l.GlobalId, out var guid) ?
            guid :
            (Guid?)null).Where(g => g != null).Select(g => g!.Value).Distinct().ToList();

        foreach (var guid in guids)
        {
            await Database.MediaFileUsages.AddAsync(new MediaFileUsage
            {
                Usage = type,
                UsedByResource = resourceId,
                MediaFileGuid = guid,
            }, cancellationToken);
        }
    }

    /// <summary>
    ///   Uploads the images with the given blob keys (or reuses already uploaded ones on re-runs)
    /// </summary>
    /// <returns>Mapping from blob key to media link destination</returns>
    private async Task<Dictionary<string, string>> UploadImages(IReadOnlyCollection<string> keys, FiderDump dump,
        MediaFolder folder, ImportStats stats, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var key in keys)
        {
            if (!dump.Blobs.TryGetValue(key, out var blob))
            {
                Logger.LogWarning("Fider image {Key} is not in the dump (was file system blob storage used?)", key);
                continue;
            }

            var name = MediaNameForBlob(blob);
            var extension = Path.GetExtension(name);

            if (!AppInfo.MediaFileTypes.Contains(extension.ToLowerInvariant()))
            {
                Logger.LogWarning("Fider image {Key} has an unsupported type, skipping it", key);
                continue;
            }

            var existing = await Database.MediaFiles.AsNoTracking()
                .FirstOrDefaultAsync(m => m.FolderId == folder.Id && m.Name == name, cancellationToken);

            if (existing != null)
            {
                if (!existing.Deleted)
                    result[key] = MediaLinkParser.FormatDestination(extension, existing.GlobalId);

                continue;
            }

            var tempFile = Path.Combine(tempFileLocks.GetTempFilePath(ImportFolder), "upload-" + name);
            await File.WriteAllBytesAsync(tempFile, blob.Data, cancellationToken);

            try
            {
                var mediaFile = await LocalMediaImport.UploadImage(Database, jobClient, fileStorage, Logger,
                    tempFile, name, folder, GroupType.Developer);

                result[key] = MediaLinkParser.FormatDestination(extension, mediaFile.GlobalId);
                ++stats.UploadedImages;
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Failed to upload Fider image {Key}", key);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        return result;
    }

    private sealed class ImportStats
    {
        public int MatchedUsers { get; set; }
        public int ImportedPosts { get; set; }
        public int SkippedPosts { get; set; }
        public int ImportedComments { get; set; }
        public int ImportedVotes { get; set; }
        public int UnmatchedVotes { get; set; }
        public int DuplicateVotes { get; set; }
        public int ImportedReactions { get; set; }
        public int DroppedReactions { get; set; }
        public int ImportedSubscriptions { get; set; }
        public int DroppedSubscriptions { get; set; }
        public int UploadedImages { get; set; }
    }
}
