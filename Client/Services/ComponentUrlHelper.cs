namespace RevolutionaryWebApp.Client.Services;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;

public class ComponentUrlHelper
{
    private readonly IJSRuntime jsRuntime;
    private readonly NavigationManager navigationManager;

    public ComponentUrlHelper(IJSRuntime jsRuntime, NavigationManager navigationManager)
    {
        this.jsRuntime = jsRuntime;
        this.navigationManager = navigationManager;
    }

    public async Task UpdateUrlHistoryIfChanged(Dictionary<string, string?> newQueryParams)
    {
        var targetUri = QueryHelpers.AddQueryString(navigationManager.Uri.Split("?")[0], newQueryParams);

        try
        {
            // Need to ask the current url from javascript as navigationManager.Uri sometimes returns
            // the *new* url somehow
            var currentUrl = await jsRuntime.InvokeAsync<string>("getCurrentURL");

            // Add new history entry if the uri would change
            if (targetUri != currentUrl)
                await jsRuntime.InvokeVoidAsync("addToHistory", targetUri);
        }
        catch (JSException e)
        {
            // Not updating the URL only affects the browser history, so this is not fatal
            await Console.Error.WriteLineAsync($"Failed to update URL history: {e.Message}");
        }
    }
}
