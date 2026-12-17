namespace RevolutionaryWebApp.Server.Controllers.Pages.Suggestions;

using Models.Suggestions;

public sealed record SuggestionTagView(long Id, string Name, string Slug, string Color, bool UserSelectable,
    bool IsPrivate)
{
    public static SuggestionTagView From(SuggestionTag tag)
    {
        return new SuggestionTagView(tag.Id, tag.Name, tag.Slug, tag.Color, tag.UserSelectable, tag.IsPrivate);
    }
}
