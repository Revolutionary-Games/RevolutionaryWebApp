namespace RevolutionaryWebApp.Shared.Utilities;

/// <summary>
///   Code section in text
/// </summary>
/// <param name="Start">Index of the first character</param>
/// <param name="End">Index after the last character</param>
/// <param name="RawHtml">True if this is a HTML element (the content is not escaped like in Markdown code)</param>
public readonly record struct CodeRegion(int Start, int End, bool RawHtml);
