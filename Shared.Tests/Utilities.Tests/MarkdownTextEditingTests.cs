namespace RevolutionaryWebApp.Shared.Tests.Utilities.Tests;

using System;
using Shared.Utilities;
using Xunit;

public class MarkdownTextEditingTests
{
    [Fact]
    public void BoldWrapsSelection()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Bold, "make this bold", 10, 14);

        Assert.Equal("make this **bold**", result.Text);
        Assert.Equal("bold", result.Text[result.SelectionStart..result.SelectionEnd]);
    }

    [Fact]
    public void BoldWithoutSelectionInsertsPlaceholder()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Bold, "ab", 1, 1);

        Assert.Equal("a**bold text**b", result.Text);
        Assert.Equal("bold text", result.Text[result.SelectionStart..result.SelectionEnd]);
    }

    [Fact]
    public void WrappingIsToggledOff()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Italic, "an *idea*", 3, 9);

        Assert.Equal("an idea", result.Text);
    }

    [Fact]
    public void ReversedSelectionIsHandled()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Strikethrough, "abc", 3, 0);

        Assert.Equal("~~abc~~", result.Text);
    }

    [Fact]
    public void ListPrefixesSelectedLines()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.BulletList, "intro\nfirst\nsecond\nend", 7, 15);

        Assert.Equal("intro\n- first\n- second\nend", result.Text);
    }

    [Fact]
    public void NumberedListCounts()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.NumberedList, "a\nb\nc", 0, 5);

        Assert.Equal("1. a\n2. b\n3. c", result.Text);
    }

    [Fact]
    public void QuoteAtCaretKeepsCaretOnText()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Quote, "line one\nline two", 12, 12);

        Assert.Equal("line one\n> line two", result.Text);
        Assert.Equal(14, result.SelectionStart);
    }

    [Fact]
    public void LinkSelectsUrlPlaceholder()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Link, "see docs", 4, 8);

        Assert.Equal("see [docs](https://)", result.Text);
        Assert.Equal("https://", result.Text[result.SelectionStart..result.SelectionEnd]);
    }

    [Fact]
    public void SelectedUrlBecomesLinkTarget()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Link, "https://example.com", 0, 19);

        Assert.Equal("[link text](https://example.com)", result.Text);
        Assert.Equal("link text", result.Text[result.SelectionStart..result.SelectionEnd]);
    }

    [Fact]
    public void MultilineCodeBecomesBlock()
    {
        var result = MarkdownTextEditing.Apply(MarkdownFormat.Code, "text\na\nb", 5, 8);

        Assert.Equal("text\n\n```\na\nb\n```\n", result.Text);
    }

    [Fact]
    public void BlockGetsOwnParagraph()
    {
        var result = MarkdownTextEditing.InsertBlock("before after", 7, 7, "![image](media:png:1)");

        Assert.Equal("before \n\n![image](media:png:1)\n\nafter", result.Text);
        Assert.Equal(result.Text.IndexOf("after", StringComparison.Ordinal), result.SelectionStart);
    }

    [Fact]
    public void ImageAltTextIsCleaned()
    {
        Assert.Equal("![my image name](x)", MarkdownTextEditing.ImageMarkdown("my [image] name", "x"));
    }
}
