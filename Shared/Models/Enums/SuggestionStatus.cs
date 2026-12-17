namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Workflow state of a suggestion. Explicit values as these are stored in the database.
/// </summary>
public enum SuggestionStatus
{
    Open = 0,
    Planned = 1,
    Started = 2,
    Completed = 3,
    Declined = 4,

    /// <summary>
    ///   Duplicate of another suggestion (see the duplicate of field)
    /// </summary>
    Duplicate = 5,
}
