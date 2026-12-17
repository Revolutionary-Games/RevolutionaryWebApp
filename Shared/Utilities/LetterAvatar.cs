namespace RevolutionaryWebApp.Shared.Utilities;

using System;
using System.Globalization;
using System.Text;

/// <summary>
///   Generates letter avatars (initials on a coloured background) for users that don't have an avatar image.
///   This is shared between the server rendered pages, the Blazor client and the avatar image generator so that
///   the same user gets the same colour everywhere. This intentionally doesn't use a cryptographic hash as those
///   are not available in the browser.
/// </summary>
public static class LetterAvatar
{
    /// <summary>
    ///   Gets one or two letter initials of a name
    /// </summary>
    public static string GetInitials(string name)
    {
        var parts = name.Trim().Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return "?";

        // Single name
        if (parts.Length == 1)
        {
            var first = new StringInfo(parts[0]);
            return first.SubstringByTextElements(0, Math.Min(2, first.LengthInTextElements)).ToUpperInvariant();
        }

        // Use the first letter of the first two words
        return (new StringInfo(parts[0]).SubstringByTextElements(0, 1) +
            new StringInfo(parts[1]).SubstringByTextElements(0, 1)).ToUpperInvariant();
    }

    /// <summary>
    ///   Generates a deterministic background colour (suitable for white text) for a name
    /// </summary>
    /// <returns>Hue (0-359), saturation (0-1) and lightness (0-1)</returns>
    public static (int Hue, double Saturation, double Lightness) GenerateBackgroundColour(string seed)
    {
        // FNV-1a hash of the name
        uint hash = 2166136261;
        foreach (var value in Encoding.UTF8.GetBytes(seed))
        {
            hash ^= value;
            hash *= 16777619;
        }

        int hue = (int)(hash % 360);

        // Saturation: 50-99%
        int saturation = (int)((hash >> 9) % 50) + 50;

        // Lightness: 30-49% to have enough contrast with white text
        int lightness = (int)((hash >> 17) % 20) + 30;

        return (hue, saturation / 100.0, lightness / 100.0);
    }

    /// <summary>
    ///   Gets the background colour as a CSS colour value
    /// </summary>
    public static string GetCssColour(string seed)
    {
        var (hue, saturation, lightness) = GenerateBackgroundColour(seed);
        return string.Create(CultureInfo.InvariantCulture,
            $"hsl({hue} {Math.Round(saturation * 100)}% {Math.Round(lightness * 100)}%)");
    }
}
