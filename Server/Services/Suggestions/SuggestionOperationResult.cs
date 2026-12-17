namespace RevolutionaryWebApp.Server.Services.Suggestions;

public enum SuggestionOperationStatus
{
    Success,
    NotFound,
    Forbidden,
    Invalid,

    /// <summary>
    ///   A daily limit (contribution budget or a suggestion specific cap) is reached. The message tells the user to
    ///   come back tomorrow.
    /// </summary>
    LimitReached,
}

/// <summary>
///   Result of a <see cref="SuggestionService"/> write operation. Shared by the HTML form and JSON API endpoints,
///   which convert this to the appropriate response.
/// </summary>
public sealed record SuggestionOperationResult(SuggestionOperationStatus Status, string? Message = null)
{
    public bool Succeeded => Status == SuggestionOperationStatus.Success;

    /// <summary>
    ///   ID of the created or modified resource (for example a new comment)
    /// </summary>
    public long? ResourceId { get; init; }

    /// <summary>
    ///   For toggle operations, the new state (true when now voted / reacted / subscribed)
    /// </summary>
    public bool ToggledOn { get; init; }

    /// <summary>
    ///   For toggle operations, the new total count (votes or reactions of the toggled type)
    /// </summary>
    public int Count { get; init; }

    public static SuggestionOperationResult Ok(long? resourceId = null)
    {
        return new SuggestionOperationResult(SuggestionOperationStatus.Success) { ResourceId = resourceId };
    }

    public static SuggestionOperationResult NotFound(string message = "Not found")
    {
        return new SuggestionOperationResult(SuggestionOperationStatus.NotFound, message);
    }

    public static SuggestionOperationResult Forbidden(string message)
    {
        return new SuggestionOperationResult(SuggestionOperationStatus.Forbidden, message);
    }

    public static SuggestionOperationResult Invalid(string message)
    {
        return new SuggestionOperationResult(SuggestionOperationStatus.Invalid, message);
    }

    public static SuggestionOperationResult LimitReached(string message)
    {
        return new SuggestionOperationResult(SuggestionOperationStatus.LimitReached, message);
    }
}
