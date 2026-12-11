namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Globalization;

public static class PostgresTimestamp
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd HH:mm:sszzz", "yyyy-MM-dd HH:mm:sszz", "yyyy-MM-dd HH:mm:ss.FFFFFFzzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFzz",
    ];

    /// <summary>
    ///   Parses a <c>timestamp with time zone</c> value as written by pg_dump (for example
    ///   <c>2020-06-20 14:27:17+02</c>) into UTC
    /// </summary>
    public static DateTime Parse(string value)
    {
        return DateTimeOffset.ParseExact(value, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None)
            .UtcDateTime;
    }
}
