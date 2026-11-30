namespace RevolutionaryWebApp.Client.Utilities;

using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

public static class MailboxHttp
{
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
