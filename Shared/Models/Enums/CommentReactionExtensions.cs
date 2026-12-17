namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;
using System.Collections.Generic;

public static class CommentReactionExtensions
{
    /// <summary>
    ///   All reactions in the order they should be shown in
    /// </summary>
    public static readonly IReadOnlyList<CommentReaction> AllReactions = Enum.GetValues<CommentReaction>();

    public static string GetEmoji(this CommentReaction reaction)
    {
        return reaction switch
        {
            CommentReaction.ThumbsUp => "\U0001F44D",
            CommentReaction.ThumbsDown => "\U0001F44E",
            CommentReaction.Smile => "\U0001F604",
            CommentReaction.Tada => "\U0001F389",
            CommentReaction.Confused => "\U0001F615",
            CommentReaction.Heart => "❤️",
            CommentReaction.Rocket => "\U0001F680",
            CommentReaction.Eyes => "\U0001F440",
            _ => throw new ArgumentOutOfRangeException(nameof(reaction), reaction, null),
        };
    }

    /// <summary>
    ///   Accessible name for a reaction
    /// </summary>
    public static string GetLabel(this CommentReaction reaction)
    {
        return reaction switch
        {
            CommentReaction.ThumbsUp => "Thumbs up",
            CommentReaction.ThumbsDown => "Thumbs down",
            CommentReaction.Smile => "Smile",
            CommentReaction.Tada => "Celebrate",
            CommentReaction.Confused => "Confused",
            CommentReaction.Heart => "Heart",
            CommentReaction.Rocket => "Rocket",
            CommentReaction.Eyes => "Eyes",
            _ => throw new ArgumentOutOfRangeException(nameof(reaction), reaction, null),
        };
    }

    /// <summary>
    ///   Finds the reaction matching an emoji character sequence. Variation selectors are ignored so that, for
    ///   example, a heart without the emoji presentation selector is also recognized.
    /// </summary>
    /// <returns>The reaction or null if not one of the supported reactions</returns>
    public static CommentReaction? FromEmoji(string emoji)
    {
        var normalized = emoji.Replace("️", string.Empty).Replace("︎", string.Empty).Trim();

        foreach (var reaction in AllReactions)
        {
            if (reaction.GetEmoji().Replace("️", string.Empty) == normalized)
                return reaction;
        }

        return null;
    }
}
