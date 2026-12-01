namespace AutomatedUITests.Fixtures;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Playwright;

public sealed class WebDriverFixture : IDisposable
{
    private const int DefaultTimeoutMilliseconds = 60000;

    private static readonly bool Headless = true;

    private readonly IPlaywright playwright;
    private readonly Task<IBrowser> browser;

    public WebDriverFixture()
    {
        // Full page reloads restart Blazor, which can take much longer on CI than locally.
        Assertions.SetDefaultExpectTimeout(DefaultTimeoutMilliseconds);
        playwright = Playwright.CreateAsync().Result;

        var options = new BrowserTypeLaunchOptions
        {
            Headless = Headless,
        };

        browser = playwright.Chromium.LaunchAsync(options);
    }

    private IBrowser Browser => browser.Result;

    public async Task<IPage> NewPage(Uri address)
    {
        var page = await Browser.NewPageAsync();
        page.SetDefaultTimeout(DefaultTimeoutMilliseconds);
        page.SetDefaultNavigationTimeout(DefaultTimeoutMilliseconds);
        try
        {
            var response = await page.GotoAsync(address.ToString());
            if (response is { Ok: false })
                throw new InvalidOperationException($"Navigation to {response.Url} returned HTTP {response.Status}");

            return page;
        }
        catch
        {
            await page.Context.CloseAsync();
            throw;
        }
    }

    /// <summary>
    ///   Waits until the app is loaded and the main "page" body div has appeared
    /// </summary>
    /// <param name="page">The page to use</param>
    public async Task WaitUntilBlazorIsLoaded(IPage page)
    {
        try
        {
            await page.Locator(".page").WaitForAsync();
        }
        catch (TimeoutException exception)
        {
            var pageErrors = (await page.PageErrorsAsync()).TakeLast(5);
            var consoleErrors = (await page.ConsoleMessagesAsync())
                .Where(message => message.Type == "error").TakeLast(5)
                .Select(message => $"{message.Location} {message.Text}");
            var failedRequests = (await page.RequestsAsync())
                .Select(request => (request.Method, request.Url, request.Failure,
                    request.ExistingResponse?.Status))
                .Where(request => request.Failure != null || request.Status >= 400)
                .TakeLast(5).Select(request =>
                    $"{request.Method} {request.Url} ({request.Failure ?? $"HTTP {request.Status}"})");
            var details = string.Join(Environment.NewLine, pageErrors.Concat(consoleErrors).Concat(failedRequests));

            throw new TimeoutException($"Blazor did not render the application layout at {page.Url}." +
                Environment.NewLine + details, exception);
        }
    }

    public async Task WaitUntilSpinnersGoAway(IPage page)
    {
        var mainContentLocator = page.Locator(".spinner-border");

        var start = DateTime.Now;

        while (await mainContentLocator.CountAsync() > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50));

            if (DateTime.Now - start > TimeSpan.FromMilliseconds(DefaultTimeoutMilliseconds))
                throw new Exception("Spinner did not disappear within time limit");
        }
    }

    public async void Dispose()
    {
        await Browser.DisposeAsync();
        playwright.Dispose();
    }
}
