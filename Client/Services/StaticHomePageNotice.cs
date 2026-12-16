namespace RevolutionaryWebApp.Client.Services;

using System;
using System.Threading.Tasks;
using Microsoft.JSInterop;

public class StaticHomePageNotice
{
    private readonly IJSRuntime jsRuntime;
    private bool fetched;
    private string? value;

    public StaticHomePageNotice(IJSRuntime jsRuntime)
    {
        this.jsRuntime = jsRuntime;
    }

    public async Task<string?> ReadNotice()
    {
        if (fetched)
            return value;

        try
        {
            value = await jsRuntime.InvokeAsync<string?>("getStaticHomePageNotice");
        }
        catch (JSException e)
        {
            await Console.Error.WriteLineAsync($"Failed to read the static home page notice: {e.Message}");
            value = null;
        }

        fetched = true;
        return value;
    }
}
