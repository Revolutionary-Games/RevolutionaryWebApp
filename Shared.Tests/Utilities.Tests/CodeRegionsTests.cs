namespace RevolutionaryWebApp.Shared.Tests.Utilities.Tests;

using System.Linq;
using Shared.Utilities;
using Xunit;

public class CodeRegionsTests
{
    [Theory]
    [InlineData("Text `code` more", "`code`")]
    [InlineData("Text ``with ` inside`` more", "``with ` inside``")]
    [InlineData("A <code>[b]</code> b", "<code>[b]</code>")]
    [InlineData("A <pre class=\"x\">\n[b]\n</pre>", "<pre class=\"x\">\n[b]\n</pre>")]
    [InlineData("Start\n```csharp\nvar x = `a`;\n```\nEnd", "```csharp\nvar x = `a`;\n```")]
    [InlineData("Start\n~~~\ncode\n", "~~~\ncode\n")]
    public void FindInMarkdown_FindsCode(string markdown, string expected)
    {
        var region = Assert.Single(CodeRegions.FindInMarkdown(markdown));

        Assert.Equal(expected, markdown[region.Start..region.End]);
    }

    [Theory]
    [InlineData("No code here")]
    [InlineData("Unclosed `backtick")]
    [InlineData("Escaped \\`not code\\`")]
    [InlineData("Span `cannot\n\ncross paragraphs`")]
    public void FindInMarkdown_IgnoresNonCode(string markdown)
    {
        Assert.Empty(CodeRegions.FindInMarkdown(markdown));
    }

    [Fact]
    public void FindInHtml_FindsCodeElements()
    {
        const string html = "<p>a <code>[x]</code></p><pre><code class=\"c\">[y]\n</code></pre><p>[z]</p>";
        var regions = CodeRegions.FindInHtml(html);

        Assert.Equal(["<code>[x]</code>", "<pre><code class=\"c\">[y]\n</code></pre>"],
            regions.Select(r => html[r.Start..r.End]));
        Assert.True(CodeRegions.Contains(regions, html.IndexOf("[x]", System.StringComparison.Ordinal)));
        Assert.True(CodeRegions.Contains(regions, html.IndexOf("[y]", System.StringComparison.Ordinal)));
        Assert.False(CodeRegions.Contains(regions, html.IndexOf("[z]", System.StringComparison.Ordinal)));
    }
}
