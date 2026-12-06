namespace RevolutionaryWebApp.Client.Utilities;

using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevolutionaryWebApp.Shared;

public static class MailboxHttp
{
    /// <summary>
    ///   Fetches mailbox content from an endpoint that requires the mailbox content header
    /// </summary>
    public static async Task<HttpResponseMessage> FetchContent(HttpClient http, string url,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(AppInfo.MailboxContentRequestHeader, AppInfo.MailboxContentRequestValue);
        return await http.SendAsync(request, cancellationToken);
    }

    public static async Task EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
        {
            using var problem = JsonDocument.Parse(message);
            if (problem.RootElement.TryGetProperty("detail", out var detail))
            {
                message = detail.GetString() ?? string.Empty;
            }
            else if (problem.RootElement.TryGetProperty("errors", out var errors))
            {
                message = string.Join(" ", errors.EnumerateObject().SelectMany(field => field.Value.EnumerateArray())
                    .Select(error => error.GetString()));
            }
            else if (problem.RootElement.TryGetProperty("title", out var title))
            {
                message = title.GetString() ?? string.Empty;
            }
        }

        throw new HttpRequestException(string.IsNullOrWhiteSpace(message) ?
            $"The server responded with {response.StatusCode}." : message, null, response.StatusCode);
    }
}
