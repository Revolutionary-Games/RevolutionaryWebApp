namespace RevolutionaryWebApp.Server.Services.FiderImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaWikiImport;
using Shared.Models.Enums;

/// <summary>
///   Data read from a plain-text PostgreSQL dump of a Fider (feedback board) database. Only the single tenant with
///   posts is read (Fider supports multiple tenants, but a self-hosted instance has just one).
/// </summary>
public class FiderDump
{
    public FiderDump(IReadOnlyDictionary<long, FiderUser> users, IReadOnlyList<FiderTag> tags,
        IReadOnlyList<FiderPost> posts, IReadOnlyList<FiderComment> comments, IReadOnlyList<FiderVote> votes,
        IReadOnlyList<FiderPostTag> postTags, IReadOnlyList<FiderReaction> reactions,
        IReadOnlyList<FiderSubscription> subscriptions, IReadOnlyList<FiderAttachment> attachments,
        IReadOnlyDictionary<string, FiderBlob> blobs)
    {
        Users = users;
        Tags = tags;
        Posts = posts;
        Comments = comments;
        Votes = votes;
        PostTags = postTags;
        Reactions = reactions;
        Subscriptions = subscriptions;
        Attachments = attachments;
        Blobs = blobs;
    }

    public IReadOnlyDictionary<long, FiderUser> Users { get; }
    public IReadOnlyList<FiderTag> Tags { get; }
    public IReadOnlyList<FiderPost> Posts { get; }
    public IReadOnlyList<FiderComment> Comments { get; }
    public IReadOnlyList<FiderVote> Votes { get; }
    public IReadOnlyList<FiderPostTag> PostTags { get; }
    public IReadOnlyList<FiderReaction> Reactions { get; }
    public IReadOnlyList<FiderSubscription> Subscriptions { get; }
    public IReadOnlyList<FiderAttachment> Attachments { get; }

    /// <summary>
    ///   Stored files keyed by their blob key (only when Fider used database blob storage)
    /// </summary>
    public IReadOnlyDictionary<string, FiderBlob> Blobs { get; }

    /// <summary>
    ///   Welcome message (Markdown) of the Fider site that was shown in its sidebar
    /// </summary>
    public string? WelcomeMessage { get; init; }

    public static async Task<FiderDump> Load(string dumpPath, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(dumpPath);
        return await Load(reader, cancellationToken);
    }

    public static async Task<FiderDump> Load(TextReader reader, CancellationToken cancellationToken)
    {
        var users = new List<(long Tenant, FiderUser User)>();
        var tags = new List<(long Tenant, FiderTag Tag)>();
        var posts = new List<(long Tenant, FiderPost Post)>();
        var comments = new List<(long Tenant, FiderComment Comment)>();
        var votes = new List<(long Tenant, FiderVote Vote)>();
        var postTags = new List<(long Tenant, FiderPostTag Tag)>();
        var reactions = new List<FiderReaction>();
        var subscriptions = new List<(long Tenant, FiderSubscription Subscription)>();
        var attachments = new List<(long Tenant, FiderAttachment Attachment)>();
        var blobs = new List<(long Tenant, FiderBlob Blob)>();
        var welcomeMessages = new Dictionary<long, string?>();

        await PostgresDumpReader.ReadTables(reader, new Dictionary<string, Action<PostgresDumpRow>>
        {
            ["users"] = row => users.Add((Tenant(row), new FiderUser(row.GetLong("id"), row["name"] ?? string.Empty,
                row["email"] ?? string.Empty))),
            ["tags"] = row => tags.Add((Tenant(row), new FiderTag(row.GetLong("id"), row.Required("name"),
                row.Required("slug"), row.Required("color"), ParseBool(row.FirstExisting("is_public") ?? "t")))),
            ["posts"] = row => posts.Add((Tenant(row), new FiderPost(row.GetLong("id"), row.GetLong("number"),
                row.Required("title"), row["slug"] ?? string.Empty, row["description"] ?? string.Empty,
                ParseOptionalLong(row["user_id"]), row.GetTimestamp("created_at"), ParseInt(row["status"]),
                row["response"], ParseOptionalLong(row["response_user_id"]),
                ParseOptionalTimestamp(row["response_date"]), ParseOptionalLong(row["original_id"])))),
            ["comments"] = row => comments.Add((Tenant(row), new FiderComment(row.GetLong("id"),
                row.GetLong("post_id"), ParseOptionalLong(row["user_id"]), row["content"] ?? string.Empty,
                row.GetTimestamp("created_at"), ParseOptionalTimestamp(row.FirstExisting("edited_at")),
                ParseOptionalTimestamp(row.FirstExisting("deleted_at"))))),
            ["post_votes"] = row => votes.Add((Tenant(row), new FiderVote(row.GetLong("post_id"),
                row.GetLong("user_id"), row.GetTimestamp("created_at")))),
            ["post_tags"] = row => postTags.Add((Tenant(row), new FiderPostTag(row.GetLong("post_id"),
                row.GetLong("tag_id")))),
            ["reactions"] = row => reactions.Add(new FiderReaction(row.GetLong("comment_id"), row.GetLong("user_id"),
                row.Required("emoji"),
                ParseOptionalTimestamp(row.FirstExisting("created_on", "created_at")) ?? DateTime.UnixEpoch)),

            // Subscriber status 1 is subscribed, 0 unsubscribed
            ["post_subscribers"] = row => subscriptions.Add((Tenant(row), new FiderSubscription(
                row.GetLong("post_id"), row.GetLong("user_id"),
                !row.HasColumn("status") || ParseInt(row["status"]) == 1))),
            ["attachments"] = row => attachments.Add((Tenant(row), new FiderAttachment(
                ParseOptionalLong(row["post_id"]), ParseOptionalLong(row["comment_id"]),
                row.Required("attachment_bkey")))),
            ["tenants"] = row => welcomeMessages[row.GetLong("id")] = row.FirstExisting("welcome_message"),
            ["blobs"] = row => blobs.Add((Tenant(row), new FiderBlob(row.Required("key"),
                ParseByteA(row.Required("file"))))),
        }, cancellationToken);

        if (posts.Count == 0)
            throw new FormatException("No posts found in the dump, is this a Fider PostgreSQL dump?");

        // Pick the tenant with the most posts
        var tenant = posts.GroupBy(p => p.Tenant).OrderByDescending(g => g.Count()).First().Key;

        var postIds = posts.Where(p => p.Tenant == tenant).Select(p => p.Post.Id).ToHashSet();
        var tenantComments = comments.Where(c => c.Tenant == tenant).Select(c => c.Comment).ToList();
        var commentIds = tenantComments.Select(c => c.Id).ToHashSet();

        return new FiderDump(
            users.Where(u => u.Tenant == tenant).ToDictionary(u => u.User.Id, u => u.User),
            tags.Where(t => t.Tenant == tenant).Select(t => t.Tag).ToList(),
            posts.Where(p => p.Tenant == tenant).Select(p => p.Post).OrderBy(p => p.Number).ToList(),
            tenantComments,
            votes.Where(v => v.Tenant == tenant && postIds.Contains(v.Vote.PostId)).Select(v => v.Vote).ToList(),
            postTags.Where(t => t.Tenant == tenant).Select(t => t.Tag).ToList(),
            reactions.Where(r => commentIds.Contains(r.CommentId)).ToList(),
            subscriptions.Where(s => s.Tenant == tenant).Select(s => s.Subscription).ToList(),
            attachments.Where(a => a.Tenant == tenant).Select(a => a.Attachment).ToList(),
            blobs.Where(b => b.Tenant == tenant).GroupBy(b => b.Blob.Key)
                .ToDictionary(g => g.Key, g => g.First().Blob))
        {
            WelcomeMessage = welcomeMessages.GetValueOrDefault(tenant),
        };
    }

    /// <summary>
    ///   Maps Fider's post status numbers to our statuses
    /// </summary>
    /// <returns>The status or null for deleted posts</returns>
    public static SuggestionStatus? MapStatus(int fiderStatus)
    {
        return fiderStatus switch
        {
            0 => SuggestionStatus.Open,
            1 => SuggestionStatus.Started,
            2 => SuggestionStatus.Completed,
            3 => SuggestionStatus.Declined,
            4 => SuggestionStatus.Planned,
            5 => SuggestionStatus.Duplicate,
            6 => null,
            _ => throw new FormatException($"Unknown Fider post status: {fiderStatus}"),
        };
    }

    /// <summary>
    ///   Parses a bytea column in the COPY text format (hex format, for example <c>\x89504e47</c>)
    /// </summary>
    public static byte[] ParseByteA(string value)
    {
        if (!value.StartsWith("\\x", StringComparison.Ordinal))
            throw new FormatException("Only the hex bytea output format is supported");

        return Convert.FromHexString(value.AsSpan(2));
    }

    private static long Tenant(PostgresDumpRow row)
    {
        return ParseOptionalLong(row.FirstExisting("tenant_id")) ?? 0;
    }

    private static long? ParseOptionalLong(string? value)
    {
        return value == null ? null : long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static int ParseInt(string? value)
    {
        return value == null ? 0 : int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static bool ParseBool(string value)
    {
        return value is "t" or "true" or "1";
    }

    private static DateTime? ParseOptionalTimestamp(string? value)
    {
        return value == null ? null : PostgresTimestamp.Parse(value);
    }
}

public sealed record FiderUser(long Id, string Name, string Email);

public sealed record FiderTag(long Id, string Name, string Slug, string Color, bool IsPublic);

public sealed record FiderPost(long Id, long Number, string Title, string Slug, string Description, long? UserId,
    DateTime CreatedAt, int Status, string? Response, long? ResponseUserId, DateTime? ResponseDate,
    long? OriginalId);

public sealed record FiderComment(long Id, long PostId, long? UserId, string Content, DateTime CreatedAt,
    DateTime? EditedAt, DateTime? DeletedAt);

public sealed record FiderVote(long PostId, long UserId, DateTime CreatedAt);

public sealed record FiderPostTag(long PostId, long TagId);

public sealed record FiderReaction(long CommentId, long UserId, string Emoji, DateTime CreatedAt);

public sealed record FiderSubscription(long PostId, long UserId, bool Subscribed);

public sealed record FiderAttachment(long? PostId, long? CommentId, string BlobKey);

public sealed record FiderBlob(string Key, byte[] Data);
