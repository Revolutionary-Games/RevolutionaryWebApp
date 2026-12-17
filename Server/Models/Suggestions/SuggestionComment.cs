namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Interfaces;
using Microsoft.EntityFrameworkCore;
using Shared;

[Index(nameof(SuggestionId), nameof(CreatedAt))]
public class SuggestionComment : ISoftDeletable
{
    public long Id { get; set; }

    public long SuggestionId { get; set; }
    public Suggestion Suggestion { get; set; } = null!;

    /// <summary>
    ///   Author of this comment. Null for imported comments whose author couldn't be matched to a user.
    /// </summary>
    public long? AuthorId { get; set; }

    public User? Author { get; set; }

    [MaxLength(AppInfo.MaxSuggestionImportedAuthorNameLength)]
    public string? ImportedAuthorName { get; set; }

    [Required]
    [MaxLength(AppInfo.MaxSuggestionCommentLength)]
    public string RawMarkdown { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EditedAt { get; set; }
    public long? EditedById { get; set; }
    public User? EditedBy { get; set; }

    /// <summary>
    ///   Set by moderation when this comment has been reported and confirmed to be against the rules
    /// </summary>
    public bool Hidden { get; set; }

    public bool Deleted { get; set; }

    public ICollection<SuggestionCommentReaction> Reactions { get; set; } =
        new HashSet<SuggestionCommentReaction>();

    public bool IsPubliclyVisible => !Deleted && !Hidden;
}
