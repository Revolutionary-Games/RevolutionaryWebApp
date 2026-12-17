namespace RevolutionaryWebApp.Server.Controllers.Pages;

using System;
using System.Globalization;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Services.Suggestions;
using Utilities;

/// <summary>
///   Main site side of the login handoff to the separate suggestions domain (see
///   <see cref="SuggestionLoginHandoff"/>)
/// </summary>
[Route("suggestions-auth")]
public class SuggestionsAuthController : Controller
{
    private readonly IConfiguration configuration;
    private readonly SuggestionLoginHandoff loginHandoff;
    private readonly ILogger<SuggestionsAuthController> logger;

    public SuggestionsAuthController(IConfiguration configuration, SuggestionLoginHandoff loginHandoff,
        ILogger<SuggestionsAuthController> logger)
    {
        this.configuration = configuration;
        this.loginHandoff = loginHandoff;
        this.logger = logger;
    }

    [HttpGet("handoff")]
    public async Task<IActionResult> Handoff([FromQuery] string? nonce, [FromQuery(Name = "return")] string? returnTo)
    {
        var suggestionsBase = configuration.GetSuggestionsBaseUrl().ToString();

        if (string.IsNullOrEmpty(returnTo) || !returnTo.StartsWith(suggestionsBase, StringComparison.Ordinal) ||
            returnTo.Contains('\\'))
        {
            returnTo = suggestionsBase;
        }

        if (configuration.GetSuggestionsDomain() == null || !loginHandoff.Available ||
            !SuggestionLoginHandoff.IsWellFormed(nonce))
        {
            return Redirect(returnTo);
        }

        Response.Headers.CacheControl = "private, no-store";

        var session = HttpContext.AuthenticatedUserSession();
        var user = HttpContext.AuthenticatedUser();

        if (session == null || user == null)
        {
            // Log in first and then come back here
            var mainBase = configuration.GetBaseUrl();
            var handoffUrl = new Uri(mainBase, "suggestions-auth/handoff") + "?nonce=" + nonce + "&return=" +
                Uri.EscapeDataString(returnTo);

            return Redirect(new Uri(mainBase, "login") + "?ReturnUrl=" + Uri.EscapeDataString(handoffUrl));
        }

        var token = await loginHandoff.CreateToken(
            session.Id + ":" + user.Id.ToString(CultureInfo.InvariantCulture), nonce!);

        logger.LogInformation("Created suggestions login handoff for user {UserId}", user.Id);

        return Redirect(suggestionsBase + "auth/callback?token=" + token + "&return=" +
            Uri.EscapeDataString(returnTo));
    }
}
