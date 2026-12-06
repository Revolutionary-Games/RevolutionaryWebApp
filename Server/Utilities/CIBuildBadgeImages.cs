namespace RevolutionaryWebApp.Server.Utilities;

using System;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Color = SixLabors.ImageSharp.Color;

/// <summary>
///   Generates small README badges (in the classic flat CI badge style) showing a CI build or job status
/// </summary>
public static class CIBuildBadgeImages
{
    public const int BadgeHeight = 20;

    private const string LabelText = "build";

    /// <summary>
    ///   Horizontal padding on each side of the texts in the badge
    /// </summary>
    private const int TextPadding = 6;

    private static readonly Color LabelColour = Color.FromPixel(new Rgb24(85, 85, 85));

    public static string GetStateText(CIBadgeState state)
    {
        return state switch
        {
            CIBadgeState.Running => "running",
            CIBadgeState.Succeeded => "passing",
            CIBadgeState.Failed => "failing",
            CIBadgeState.Unknown => "unknown",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
        };
    }

    public static Rgb24 GetStateColour(CIBadgeState state)
    {
        return state switch
        {
            CIBadgeState.Running => new Rgb24(223, 179, 23),
            CIBadgeState.Succeeded => new Rgb24(68, 204, 17),
            CIBadgeState.Failed => new Rgb24(224, 93, 68),
            CIBadgeState.Unknown => new Rgb24(159, 159, 159),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
        };
    }

    /// <summary>
    ///   Generates a PNG badge for the given state
    /// </summary>
    public static byte[] GenerateBadge(CIBadgeState state)
    {
        var font = TranslationProgressImages.Font.CreateFont(11, FontStyle.Regular);
        var valueText = GetStateText(state);

        var labelWidth = (int)Math.Ceiling(TranslationProgressImages.Measure(LabelText, font)) + TextPadding * 2;
        var valueWidth = (int)Math.Ceiling(TranslationProgressImages.Measure(valueText, font)) + TextPadding * 2;
        var width = labelWidth + valueWidth;

        var shadow = Brushes.Solid(Color.FromPixel(new Rgba32(1, 1, 1, 77)));
        var white = Brushes.Solid(Color.White);

        using var image = new Image<Rgba32>(width, BadgeHeight);
        image.Mutate(context => context.Paint(canvas =>
        {
            canvas.Clip(new RoundedRectanglePolygon(0, 0, width, BadgeHeight, 3));

            canvas.Fill(Brushes.Solid(LabelColour), new RectanglePolygon(0, 0, labelWidth, BadgeHeight));
            canvas.Fill(Brushes.Solid(Color.FromPixel(GetStateColour(state))),
                new RectanglePolygon(labelWidth, 0, valueWidth, BadgeHeight));

            // Subtle vertical shading like the classic flat badge style
            canvas.Fill(new LinearGradientBrush(new PointF(0, 0), new PointF(0, BadgeHeight),
                    GradientRepetitionMode.None, new ColorStop(0, Color.FromPixel(new Rgba32(187, 187, 187, 26))),
                    new ColorStop(1, Color.FromPixel(new Rgba32(0, 0, 0, 26)))),
                new RectanglePolygon(0, 0, width, BadgeHeight));

            TranslationProgressImages.DrawBadgeText(canvas, font, LabelText, labelWidth / 2.0f, shadow, white);
            TranslationProgressImages.DrawBadgeText(canvas, font, valueText, labelWidth + valueWidth / 2.0f, shadow,
                white);
        }));

        return TranslationProgressImages.Encode(image, false);
    }
}
