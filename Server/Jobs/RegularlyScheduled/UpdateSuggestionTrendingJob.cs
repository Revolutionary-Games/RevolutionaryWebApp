namespace RevolutionaryWebApp.Server.Jobs.RegularlyScheduled;

using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Services.Suggestions;

/// <summary>
///   Recalculates suggestion trending scores so that the trending sort order reflects recent activity
/// </summary>
[DisableConcurrentExecution(600)]
public class UpdateSuggestionTrendingJob : IJob
{
    private readonly SuggestionService suggestionService;

    public UpdateSuggestionTrendingJob(SuggestionService suggestionService)
    {
        this.suggestionService = suggestionService;
    }

    public Task Execute(CancellationToken cancellationToken)
    {
        return suggestionService.UpdateTrendingScores(cancellationToken);
    }
}
