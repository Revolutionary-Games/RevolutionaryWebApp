namespace RevolutionaryWebApp.Shared.Utilities;

/// <summary>
///   Result of a text edit: the new text and the selection to show afterwards
/// </summary>
public readonly record struct MarkdownEditResult(string Text, int SelectionStart, int SelectionEnd);
