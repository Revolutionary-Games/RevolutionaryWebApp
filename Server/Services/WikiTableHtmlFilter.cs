namespace RevolutionaryWebApp.Server.Services;

using System;
using System.Linq;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

/// <summary>
///   Wraps wiki tables in containers that allow horizontal scrolling and showing the table in fullscreen
///   (the button for that is added by the wiki script)
/// </summary>
internal sealed class WikiTableHtmlFilter : IPageHtmlFilter
{
    public const string WrapperClass = "wiki-table";
    public const string ScrollClass = "wiki-table-scroll";
    public const string WideClass = "wiki-table-wide";

    /// <summary>
    ///   Tables with at least this many columns get minimum column widths so that they scroll horizontally instead
    ///   of squeezing text into very narrow columns
    /// </summary>
    public const int WideTableColumns = 4;

    public bool WantsToProcess(string html, PageHtmlContext context)
    {
        return context.IsWiki && html.Contains("<table", StringComparison.OrdinalIgnoreCase);
    }

    public ValueTask<bool> Process(IHtmlElement body, PageHtmlContext context)
    {
        var document = body.Owner!;
        bool changed = false;

        foreach (var table in body.QuerySelectorAll("table").ToList())
        {
            // Infobox tables are laid out by their box, nested tables scroll with their parent, and already wrapped
            // tables don't need another wrapper
            if (table.ParentElement?.Closest($".wiki-infobox, .wiki-float-right, table, .{ScrollClass}") != null)
                continue;

            var wrapper = document.CreateElement("div");
            wrapper.ClassList.Add(WrapperClass);

            if (CountColumns(table) >= WideTableColumns)
                wrapper.ClassList.Add(WideClass);

            var scroll = document.CreateElement("div");
            scroll.ClassList.Add(ScrollClass);

            table.Parent!.InsertBefore(wrapper, table);
            scroll.AppendChild(table);
            wrapper.AppendChild(scroll);
            changed = true;
        }

        return ValueTask.FromResult(changed);
    }

    private static int CountColumns(IElement table)
    {
        int columns = 0;

        foreach (var row in table.QuerySelectorAll("tr"))
        {
            // Rows of nested tables don't count
            if (row.Closest("table") != table)
                continue;

            int rowColumns = 0;
            foreach (var cell in row.Children)
            {
                if (cell is not IHtmlTableCellElement tableCell)
                    continue;

                rowColumns += Math.Max(1, tableCell.ColumnSpan);
            }

            columns = Math.Max(columns, rowColumns);
        }

        return columns;
    }
}
