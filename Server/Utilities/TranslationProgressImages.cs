namespace RevolutionaryWebApp.Server.Utilities;

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Shared.Models;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Color = SixLabors.ImageSharp.Color;

/// <summary>
///   Generates raster images summarising overall translation progress of a project (social preview card and a
///   small README badge).
/// </summary>
public static class TranslationProgressImages
{
    /// <summary>
    ///   Width of the 16:9 overview image, matches the main site content width
    /// </summary>
    public const int OverviewWidth = 900;

    /// <summary>
    ///   Height of the overview image. 900 doesn't divide evenly for 16:9 so this is rounded down from 506.25.
    /// </summary>
    public const int OverviewHeight = 506;

    /// <summary>
    ///   Badge size matches the shields.io Weblate progress badge (with a logo) that this replaces so that README
    ///   layouts don't change.
    /// </summary>
    public const int BadgeWidth = 117;

    public const int BadgeHeight = 20;

    /// <summary>
    ///   Width of the left (label) part of the badge
    /// </summary>
    public const int BadgeLabelWidth = 82;

    private const string FontResourceName = "RevolutionaryWebApp.Server.TranslationWidgets.Lato-Black.ttf";

    private const float ContentLeft = 205;

    private static readonly Lazy<FontFamily> FontLoader = new(LoadFont);

    private static readonly Color BadgeLabelColour = Color.FromPixel(new Rgb24(85, 85, 85));

    private static readonly Color OverviewAccent = Color.FromPixel(new Rgb24(46, 204, 154));
    private static readonly Color OverviewAccentSecondary = Color.FromPixel(new Rgb24(0, 194, 220));

    public static FontFamily Font => FontLoader.Value;

    /// <summary>
    ///   Calculates the overall translated percentage (all enabled languages, all active strings)
    /// </summary>
    /// <returns>Percentage in range 0-100</returns>
    public static double CalculateOverallPercentage(TranslationLanguageDTO[] languages)
    {
        long total = languages.Sum(language => (long)language.Total);
        if (total <= 0)
            return 0;

        long translated = languages.Sum(language => (long)Math.Min(language.Translated, language.Total));
        return Math.Clamp(100.0 * translated / total, 0, 100);
    }

    /// <summary>
    ///   Formats a percentage as a whole number. This rounds down so that 100% is only shown when everything is
    ///   really done.
    /// </summary>
    public static string FormatPercentage(double percentage)
    {
        return ((int)Math.Floor(Math.Clamp(percentage, 0, 100))).ToString(CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    ///   Picks the badge value colour based on the progress
    /// </summary>
    public static Rgb24 GetBadgeColour(double percentage)
    {
        return percentage switch
        {
            >= 100 => new Rgb24(68, 204, 17),
            >= 90 => new Rgb24(151, 202, 0),
            >= 75 => new Rgb24(164, 166, 29),
            >= 50 => new Rgb24(223, 179, 23),
            _ => new Rgb24(221, 67, 67),
        };
    }

    public static byte[] GenerateOverview(string projectName, int strings, int languages, double percentage,
        bool webp)
    {
        var font = Font;
        var headingFont = font.CreateFont(34, FontStyle.Regular);
        var statisticFont = font.CreateFont(36, FontStyle.Regular);
        var statisticLabelFont = font.CreateFont(14, FontStyle.Regular);
        var buttonFont = font.CreateFont(21, FontStyle.Regular);
        var callToActionFont = font.CreateFont(23, FontStyle.Regular);

        const float maxTitleWidth = OverviewWidth - ContentLeft - 40;
        const string titlePrefix = "Project ";
        var titleFont = font.CreateFont(48, FontStyle.Regular);
        while (titleFont.Size > 18 && Measure(titlePrefix + projectName, titleFont) > maxTitleWidth)
            titleFont = font.CreateFont(titleFont.Size - 2, FontStyle.Regular);

        var white = Color.White;
        var softWhite = Color.FromPixel(new Rgba32(255, 255, 255, 170));
        var boxBorder = Color.FromPixel(new Rgba32(255, 255, 255, 220));
        var darkText = Color.FromPixel(new Rgb24(22, 52, 48));

        var percentText = FormatPercentage(percentage);

        using var image = new Image<Rgba32>(OverviewWidth, OverviewHeight);
        image.Mutate(context => context.Paint(canvas =>
        {
            canvas.Fill(new LinearGradientBrush(new PointF(0, 0), new PointF(OverviewWidth, OverviewHeight),
                    GradientRepetitionMode.None,
                    new ColorStop(0, Color.FromPixel(new Rgb24(13, 46, 42))),
                    new ColorStop(0.55f, Color.FromPixel(new Rgb24(18, 74, 68))),
                    new ColorStop(1, Color.FromPixel(new Rgb24(12, 52, 44)))),
                new RectanglePolygon(0, 0, OverviewWidth, OverviewHeight));

            DrawBackgroundWaves(canvas);

            DrawGlobe(canvas, new PointF(112, 100), 60, 11,
                new LinearGradientBrush(new PointF(52, 40), new PointF(172, 160), GradientRepetitionMode.None,
                    new ColorStop(0, OverviewAccentSecondary), new ColorStop(1, OverviewAccent)));

            canvas.DrawText(new RichTextOptions(headingFont)
            {
                Origin = new PointF(ContentLeft, 82),
                VerticalAlignment = VerticalAlignment.Center,
                Tracking = 0.12f,
            }, "TRANSLATIONS", Brushes.Solid(white), null);

            var prefixWidth = Measure(titlePrefix, titleFont);
            canvas.DrawText(new RichTextOptions(titleFont)
            {
                Origin = new PointF(ContentLeft, 160),
                VerticalAlignment = VerticalAlignment.Center,
            }, titlePrefix, Brushes.Solid(softWhite), null);
            canvas.DrawText(new RichTextOptions(titleFont)
            {
                Origin = new PointF(ContentLeft + prefixWidth, 160),
                VerticalAlignment = VerticalAlignment.Center,
            }, projectName, Brushes.Solid(white), null);

            const float boxWidth = 205;
            const float boxHeight = 100;
            const float boxSpacing = 20;
            const float boxTop = 215;

            var statistics = new[]
            {
                (strings.ToString("N0", CultureInfo.InvariantCulture), "STRINGS"),
                (languages.ToString("N0", CultureInfo.InvariantCulture), "LANGUAGES"),
                (percentText, "TRANSLATED"),
            };

            var boxPen = Pens.Solid(boxBorder, 2);
            for (int i = 0; i < statistics.Length; ++i)
            {
                var x = ContentLeft + i * (boxWidth + boxSpacing);
                canvas.Draw(boxPen, new RoundedRectanglePolygon(x, boxTop, boxWidth, boxHeight, 12));

                canvas.DrawText(new RichTextOptions(statisticFont)
                {
                    Origin = new PointF(x + boxWidth / 2, boxTop + 41),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }, statistics[i].Item1, Brushes.Solid(white), null);

                canvas.DrawText(new RichTextOptions(statisticLabelFont)
                {
                    Origin = new PointF(x + boxWidth / 2, boxTop + 79),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Tracking = 0.1f,
                }, statistics[i].Item2, Brushes.Solid(softWhite), null);
            }

            // Overall progress bar spanning the statistic boxes
            const float barTop = boxTop + boxHeight + 26;
            const float barHeight = 14;
            const float barWidth = boxWidth * 3 + boxSpacing * 2;
            canvas.Fill(Brushes.Solid(Color.FromPixel(new Rgba32(255, 255, 255, 40))),
                new RoundedRectanglePolygon(ContentLeft, barTop, barWidth, barHeight, barHeight / 2));

            var filled = barWidth * (float)Math.Clamp(percentage, 0, 100) / 100;
            if (filled > 0)
            {
                canvas.Fill(new LinearGradientBrush(new PointF(ContentLeft, 0),
                        new PointF(ContentLeft + barWidth, 0), GradientRepetitionMode.None,
                        new ColorStop(0, OverviewAccentSecondary), new ColorStop(1, OverviewAccent)),
                    new RoundedRectanglePolygon(ContentLeft, barTop, Math.Max(filled, barHeight), barHeight,
                        barHeight / 2));
            }

            // Call to action
            const float buttonTop = 400;
            const float buttonHeight = 62;
            const float buttonWidth = 210;
            canvas.Fill(Brushes.Solid(white),
                new RoundedRectanglePolygon(ContentLeft, buttonTop, buttonWidth, buttonHeight, buttonHeight / 2));
            canvas.DrawText(new RichTextOptions(buttonFont)
            {
                Origin = new PointF(ContentLeft + buttonWidth / 2, buttonTop + buttonHeight / 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }, "Help translate", Brushes.Solid(darkText), null);

            const string andText = "and ";
            var andX = ContentLeft + buttonWidth + 28;
            canvas.DrawText(new RichTextOptions(callToActionFont)
            {
                Origin = new PointF(andX, buttonTop + buttonHeight / 2),
                VerticalAlignment = VerticalAlignment.Center,
            }, andText, Brushes.Solid(Color.FromPixel(new Rgba32(46, 204, 154, 170))), null);
            canvas.DrawText(new RichTextOptions(callToActionFont)
            {
                Origin = new PointF(andX + Measure(andText, callToActionFont), buttonTop + buttonHeight / 2),
                VerticalAlignment = VerticalAlignment.Center,
            }, "join the community", Brushes.Solid(OverviewAccent), null);
        }));

        return Encode(image, webp);
    }

    public static byte[] GenerateBadge(double percentage, bool webp)
    {
        var font = Font;
        var labelFont = font.CreateFont(11, FontStyle.Regular);
        var percentText = FormatPercentage(percentage);

        const int valueWidth = BadgeWidth - BadgeLabelWidth;
        var valueFont = labelFont;
        while (valueFont.Size > 7 && Measure(percentText, valueFont) > valueWidth - 6)
            valueFont = font.CreateFont(valueFont.Size - 0.5f, FontStyle.Regular);

        var shadow = Brushes.Solid(Color.FromPixel(new Rgba32(1, 1, 1, 77)));
        var white = Brushes.Solid(Color.White);

        using var image = new Image<Rgba32>(BadgeWidth, BadgeHeight);
        image.Mutate(context => context.Paint(canvas =>
        {
            canvas.Clip(new RoundedRectanglePolygon(0, 0, BadgeWidth, BadgeHeight, 3));

            canvas.Fill(Brushes.Solid(BadgeLabelColour), new RectanglePolygon(0, 0, BadgeLabelWidth, BadgeHeight));
            canvas.Fill(Brushes.Solid(Color.FromPixel(GetBadgeColour(percentage))),
                new RectanglePolygon(BadgeLabelWidth, 0, valueWidth, BadgeHeight));

            // Subtle vertical shading like the classic flat badge style
            canvas.Fill(new LinearGradientBrush(new PointF(0, 0), new PointF(0, BadgeHeight),
                    GradientRepetitionMode.None, new ColorStop(0, Color.FromPixel(new Rgba32(187, 187, 187, 26))),
                    new ColorStop(1, Color.FromPixel(new Rgba32(0, 0, 0, 26)))),
                new RectanglePolygon(0, 0, BadgeWidth, BadgeHeight));

            DrawGlobe(canvas, new PointF(12, 10), 6, 1.25f, Brushes.Solid(OverviewAccent), false);

            var labelCentre = 19 + (BadgeLabelWidth - 19) / 2.0f;
            DrawBadgeText(canvas, labelFont, "translated", labelCentre, shadow, white);
            DrawBadgeText(canvas, valueFont, percentText, BadgeLabelWidth + valueWidth / 2.0f, shadow, white);
        }));

        return Encode(image, webp);
    }

    internal static void DrawBadgeText(DrawingCanvas canvas, Font font, string text, float centreX, Brush shadow,
        Brush brush)
    {
        canvas.DrawText(new RichTextOptions(font)
        {
            Origin = new PointF(centreX, 11),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        }, text, shadow, null);
        canvas.DrawText(new RichTextOptions(font)
        {
            Origin = new PointF(centreX, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        }, text, brush, null);
    }

    internal static float Measure(string text, Font font)
    {
        var width = TextMeasurer.MeasureAdvance(text, new TextOptions(font)).Width;

        // Trailing whitespace is not included in the measured advance, so add it manually
        int trailingSpaces = text.Length - text.TrimEnd(' ').Length;
        if (trailingSpaces > 0)
        {
            var spaceWidth = TextMeasurer.MeasureAdvance("a a", new TextOptions(font)).Width -
                TextMeasurer.MeasureAdvance("aa", new TextOptions(font)).Width;
            width += spaceWidth * trailingSpaces;
        }

        return width;
    }

    internal static byte[] Encode(Image<Rgba32> image, bool webp)
    {
        using var output = new MemoryStream();
        if (webp)
        {
            image.SaveAsWebp(output, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless });
        }
        else
        {
            image.SaveAsPng(output);
        }

        return output.ToArray();
    }

    /// <summary>
    ///   Draws a simple outlined globe (common symbol for languages / translations)
    /// </summary>
    private static void DrawGlobe(DrawingCanvas canvas, PointF centre, float radius, float thickness, Brush brush,
        bool detailed = true)
    {
        var pen = Pens.Solid(brush, thickness);
        canvas.Draw(pen, new EllipsePolygon(centre, radius));
        canvas.Draw(pen, new EllipsePolygon(centre, new SizeF(radius * (detailed ? 0.95f : 0.85f), radius * 2)));
        canvas.DrawLine(pen, new PointF(centre.X - radius, centre.Y), new PointF(centre.X + radius, centre.Y));

        // Small sizes become unreadable with more lines
        if (!detailed)
            return;

        canvas.DrawLine(pen, new PointF(centre.X, centre.Y - radius), new PointF(centre.X, centre.Y + radius));

        // Latitude lines a bit up and down from the equator
        var offset = radius * 0.5f;
        var halfChord = (float)Math.Sqrt(radius * radius - offset * offset);
        canvas.DrawLine(pen, new PointF(centre.X - halfChord, centre.Y - offset),
            new PointF(centre.X + halfChord, centre.Y - offset));
        canvas.DrawLine(pen, new PointF(centre.X - halfChord, centre.Y + offset),
            new PointF(centre.X + halfChord, centre.Y + offset));
    }

    private static void DrawBackgroundWaves(DrawingCanvas canvas)
    {
        var pen = Pens.Solid(Color.FromPixel(new Rgba32(120, 230, 200, 22)), 1.5f);
        const int lines = 26;
        for (int i = 0; i < lines; ++i)
        {
            var t = i / (float)(lines - 1);
            canvas.DrawBezier(pen,
                new PointF(-50, OverviewHeight * (0.45f + 0.65f * t)),
                new PointF(OverviewWidth * 0.35f, OverviewHeight * (0.95f - 0.25f * t)),
                new PointF(OverviewWidth * 0.6f, OverviewHeight * (0.05f + 0.55f * t)),
                new PointF(OverviewWidth + 50, OverviewHeight * (-0.05f + 0.6f * t)));
        }
    }

    private static FontFamily LoadFont()
    {
        using var fontStream = typeof(TranslationProgressImages).Assembly.GetManifestResourceStream(FontResourceName) ??
            throw new InvalidOperationException("Embedded translation widget font resource is missing");
        var fontCollection = new FontCollection();
        return fontCollection.Add(fontStream);
    }
}
