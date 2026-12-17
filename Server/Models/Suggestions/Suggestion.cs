namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Interfaces;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using Shared;
using Shared.Models.Enums;

/// <summary>
///   A user suggestion (feature request / idea) that other users can vote and comment on. The ID is also the
///   public number of the suggestion shown in URLs.
/// </summary>
[Index(nameof(Status), nameof(Deleted))]
[Index(nameof(CreatedAt))]
[Index(nameof(VoteCount))]
[Index(nameof(TrendingScore))]
[Index(nameof(CommentCount))]
[Index(nameof(LastActivityAt))]
public class Suggestion : UpdateableModel, ISoftDeletable
{
    [Required]
    [MaxLength(AppInfo.MaxSuggestionTitleLength)]
    public string Title { get; set; } = string.Empty;

    /// <summary>
    ///   URL slug generated from the title. Only used to make nicer URLs; lookups always happen by ID.
    /// </summary>
    [Required]
    [MaxLength(AppInfo.MaxSuggestionSlugLength)]
    public string Slug { get; set; } = string.Empty;

    [Required]
    [MaxLength(AppInfo.MaxSuggestionTextLength)]
    public string RawMarkdown { get; set; } = string.Empty;

    /// <summary>
    ///   Author of this suggestion. Null for imported suggestions whose author couldn't be matched to a user.
    /// </summary>
    public long? AuthorId { get; set; }

    public User? Author { get; set; }

    /// <summary>
    ///   Original author name of an imported suggestion when <see cref="AuthorId"/> could not be determined
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionImportedAuthorNameLength)]
    public string? ImportedAuthorName { get; set; }

    public SuggestionStatus Status { get; set; } = SuggestionStatus.Open;

    /// <summary>
    ///   When <see cref="Status"/> is <see cref="SuggestionStatus.Duplicate"/>, this is the original suggestion
    /// </summary>
    public long? DuplicateOfId { get; set; }

    public Suggestion? DuplicateOf { get; set; }

    /// <summary>
    ///   Official response (from a developer) to this suggestion, shown prominently
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionResponseLength)]
    public string? ResponseMarkdown { get; set; }

    public long? RespondedById { get; set; }
    public User? RespondedBy { get; set; }
    public DateTime? RespondedAt { get; set; }

    /// <summary>
    ///   Original name of an imported responder that couldn't be matched to a user
    /// </summary>
    [MaxLength(AppInfo.MaxSuggestionImportedAuthorNameLength)]
    public string? ImportedResponderName { get; set; }

    /// <summary>
    ///   Number of <see cref="Votes"/>. Denormalized to allow efficient sorting.
    /// </summary>
    public int VoteCount { get; set; }

    /// <summary>
    ///   Votes from imported data that couldn't be matched to existing users. These can't be removed or changed.
    /// </summary>
    public int ImportedVoteCount { get; set; }

    /// <summary>
    ///   Number of visible (not deleted or hidden) comments
    /// </summary>
    public int CommentCount { get; set; }

    /// <summary>
    ///   Time of the latest vote, comment or edit. Used for trending calculation.
    /// </summary>
    public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    ///   Periodically recalculated score for the trending sort order
    /// </summary>
    public double TrendingScore { get; set; }

    public DateTime? EditedAt { get; set; }
    public long? EditedById { get; set; }
    public User? EditedBy { get; set; }

    /// <summary>
    ///   Set when a moderator hides this suggestion due to a report. Hidden suggestions are only visible to
    ///   developers.
    /// </summary>
    public bool Hidden { get; set; }

    public bool Deleted { get; set; }

    /// <summary>
    ///   When true, only developers can add new comments (for example to stop a heated discussion)
    /// </summary>
    public bool CommentsLocked { get; set; }

    public NpgsqlTsVector? SearchVector { get; set; }

    public ICollection<SuggestionTag> Tags { get; set; } = new HashSet<SuggestionTag>();
    public ICollection<SuggestionVote> Votes { get; set; } = new HashSet<SuggestionVote>();
    public ICollection<SuggestionComment> Comments { get; set; } = new HashSet<SuggestionComment>();

    public ICollection<SuggestionSubscription> Subscriptions { get; set; } =
        new HashSet<SuggestionSubscription>();

    public ICollection<Suggestion> Duplicates { get; set; } = new HashSet<Suggestion>();

    /// <summary>
    ///   Total votes including imported ones that are not linked to users
    /// </summary>
    [NotMapped]
    public int TotalVotes => VoteCount + ImportedVoteCount;

    /// <summary>
    ///   True when this suggestion should be visible to normal users
    /// </summary>
    [NotMapped]
    public bool IsPubliclyVisible => !Deleted && !Hidden;
}
