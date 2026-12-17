namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Fixed set of emoji reactions that can be placed on comments. Explicit values as these are stored in the
///   database. <see cref="CommentReactionExtensions"/> has the emoji characters.
/// </summary>
public enum CommentReaction
{
    ThumbsUp = 0,
    ThumbsDown = 1,
    Smile = 2,
    Tada = 3,
    Confused = 4,
    Heart = 5,
    Rocket = 6,
    Eyes = 7,
}
