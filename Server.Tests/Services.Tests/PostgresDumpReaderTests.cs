namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Server.Services.MediaWikiImport;
using Xunit;

public class PostgresDumpReaderTests
{
    private const string Dump = "--\n-- PostgreSQL database dump\n--\n\n" +
        "CREATE TABLE mediawiki.page (\n    page_id integer NOT NULL\n);\n\n" +
        "COPY mediawiki.other (a, b) FROM stdin;\n1\tignored\n\\.\n\n" +
        "COPY mediawiki.page (page_id, page_title, page_note) FROM stdin;\n" +
        "1\tMain_Page\t\\N\n" +
        "2\tTab\\there\tline\\nbreak and back\\\\slash\n" +
        "\\.\n\n";

    [Fact]
    public async Task ReadTables_ReadsOnlyWantedTableRows()
    {
        var rows = new List<(long Id, string Title, string? Note)>();

        await PostgresDumpReader.ReadTables(new StringReader(Dump), new Dictionary<string, Action<PostgresDumpRow>>
        {
            ["page"] = row => rows.Add((row.GetLong("page_id"), row.Required("page_title"), row["page_note"])),
        }, CancellationToken.None);

        Assert.Equal(2, rows.Count);
        Assert.Equal((1, "Main_Page", null), rows[0]);
        Assert.Equal((2, "Tab\there", "line\nbreak and back\\slash"), rows[1]);
    }

    [Fact]
    public async Task ReadTables_ThrowsOnTruncatedDump()
    {
        await Assert.ThrowsAsync<FormatException>(() => PostgresDumpReader.ReadTables(
            new StringReader("COPY mediawiki.page (page_id) FROM stdin;\n1\n"),
            new Dictionary<string, Action<PostgresDumpRow>> { ["page"] = _ => { } },
            CancellationToken.None));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(@"a\tb", "a\tb")]
    [InlineData(@"\101\x42", "AB")]
    [InlineData(@"\\N", @"\N")]
    public void Unescape_HandlesCopyEscapes(string input, string expected)
    {
        Assert.Equal(expected, PostgresDumpReader.Unescape(input));
    }

    [Fact]
    public void Timestamp_IsConvertedToUtc()
    {
        Assert.Equal(new DateTime(2020, 6, 20, 12, 27, 17, DateTimeKind.Utc),
            PostgresTimestamp.Parse("2020-06-20 14:27:17+02"));
    }

    [Fact]
    public void ImagePath_UsesMediaWikiHashedFolders()
    {
        var image = new MediaWikiImage("Agate.PNG", 1, 1, string.Empty);

        Assert.Equal("c/c1/Agate.PNG", image.GetRelativePath());
    }
}
