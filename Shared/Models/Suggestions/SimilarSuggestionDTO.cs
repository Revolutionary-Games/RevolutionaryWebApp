namespace RevolutionaryWebApp.Shared.Models.Suggestions;

using Enums;

public class SimilarSuggestionDTO
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Votes { get; set; }
    public SuggestionStatus Status { get; set; }
}
