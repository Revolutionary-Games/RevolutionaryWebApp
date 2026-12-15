namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using Server.Services;
using Xunit;

public class WikiTableHtmlFilterTests
{
    private const string BaseUrl = "https://example.com/wiki/";

    private readonly PageHtmlPipeline pipeline = new(new WikiTableHtmlFilter());

    [Fact]
    public async Task WikiTableFilter_WrapsTablesAndMarksWideOnes()
    {
        var html = await pipeline.Process(
            "<table><tr><th>A</th><th>B</th></tr></table>" +
            "<table><tr><th colspan=\"2\">A</th><th>B</th><th>C</th></tr></table>", BaseUrl,
            new PageHtmlContext(false, null, false, true));

        var document = new HtmlParser().ParseDocument(html);
        var wrappers = document.QuerySelectorAll(".wiki-table");

        Assert.Equal(2, wrappers.Length);
        Assert.False(wrappers[0].ClassList.Contains(WikiTableHtmlFilter.WideClass));
        Assert.True(wrappers[1].ClassList.Contains(WikiTableHtmlFilter.WideClass));
        Assert.Equal(2, document.QuerySelectorAll(".wiki-table > .wiki-table-scroll > table").Length);
    }

    [Fact]
    public async Task WikiTableFilter_SkipsInfoboxAndNestedTables()
    {
        var html = await pipeline.Process(
            "<aside class=\"wiki-infobox\"><table><tr><td>A</td></tr></table></aside>" +
            "<table><tr><td><table><tr><td>Nested</td></tr></table></td></tr></table>", BaseUrl,
            new PageHtmlContext(false, null, false, true));

        var document = new HtmlParser().ParseDocument(html);

        Assert.Single(document.QuerySelectorAll(".wiki-table"));
        Assert.Null(document.QuerySelector(".wiki-infobox .wiki-table"));
    }

    [Fact]
    public async Task WikiTableFilter_DoesNotChangeNonWikiPages()
    {
        const string original = "<table><tr><td>A</td></tr></table>";

        var html = await pipeline.Process(original, BaseUrl, new PageHtmlContext(false, null, false));

        Assert.Equal(original, html);
    }
}
