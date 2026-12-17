namespace RevolutionaryWebApp.Shared.Models.Enums;

using System;

public static class SuggestionListViewExtensions
{
    public static string GetDisplayName(this SuggestionListView view)
    {
        return view switch
        {
            SuggestionListView.Trending => "Trending",
            SuggestionListView.Recent => "Recent",
            SuggestionListView.MostWanted => "Most Wanted",
            SuggestionListView.MostDiscussed => "Most Discussed",
            SuggestionListView.MyVotes => "My Votes",
            SuggestionListView.MyPosts => "My Posts",
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, null),
        };
    }

    public static string GetSlug(this SuggestionListView view)
    {
        return view switch
        {
            SuggestionListView.Trending => "trending",
            SuggestionListView.Recent => "recent",
            SuggestionListView.MostWanted => "most-wanted",
            SuggestionListView.MostDiscussed => "most-discussed",
            SuggestionListView.MyVotes => "my-votes",
            SuggestionListView.MyPosts => "my-posts",
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, null),
        };
    }

    public static SuggestionListView? FromSlug(string? slug)
    {
        foreach (var view in Enum.GetValues<SuggestionListView>())
        {
            if (string.Equals(view.GetSlug(), slug, StringComparison.OrdinalIgnoreCase))
                return view;
        }

        return null;
    }
}
