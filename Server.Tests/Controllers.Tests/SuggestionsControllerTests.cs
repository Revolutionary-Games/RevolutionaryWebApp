namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using NSubstitute;
using Server.Authorization;
using Server.Controllers.Pages;
using Server.Filters;
using Server.Models;
using Server.Models.Suggestions;
using Server.Services;
using Server.Services.Suggestions;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Shared.Services;
using StackExchange.Redis;
using Xunit;

public sealed class SuggestionsControllerTests : IClassFixture<RealUnitTestDatabaseFixture>, IAsyncLifetime
{
    private const string Csrf = "test-token";

    private readonly RealUnitTestDatabaseFixture fixture;
    private readonly List<long> createdUsers = new();

    private WebApplication app = null!;
    private ApplicationDbContext database = null!;
    private AsyncServiceScope scope;

    public SuggestionsControllerTests(RealUnitTestDatabaseFixture fixture)
    {
        this.fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        app = await CreateApp(null, null);

        scope = app.Services.CreateAsyncScope();
        database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    }

    [Fact]
    public async Task AnonymousListAndPageRender()
    {
        var (author, _) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Anonymous rendering test suggestion");

        using var client = app.GetTestClient();

        // Other test classes create suggestions in parallel in the same database, so a plain recent list can push
        // this suggestion off the first page. Searching for the title keeps the list deterministic.
        const string search = "q=Anonymous+rendering";

        var list = await client.GetAsync($"/suggestions?view=recent&{search}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var html = await list.Content.ReadAsStringAsync();
        Assert.Contains("Anonymous rendering test suggestion", html);
        Assert.Contains("Sign in", html);
        Assert.DoesNotContain(Csrf, html);

        var page = await client.GetAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Sign in</a> to vote and comment", await page.Content.ReadAsStringAsync());

        var wrongSlug = await client.GetAsync($"/suggestions/{suggestion.Id}/wrong");
        Assert.Equal(HttpStatusCode.MovedPermanently, wrongSlug.StatusCode);
        Assert.EndsWith($"/suggestions/{suggestion.Id}/{suggestion.Slug}", wrongSlug.Headers.Location?.ToString());

        var missing = await client.GetAsync("/suggestions/999999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Pages can be cached, so the sign-in link must not contain the raw query string of the request
        var junk = await client.GetStringAsync("/suggestions?view=recent&junkParameter=1");
        Assert.DoesNotContain("junkParameter", junk);
        var junkPage = await client.GetStringAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}?junkParameter=1");
        Assert.DoesNotContain("junkParameter", junkPage);

        // Unknown tags are ignored
        var unknownTag = await client.GetAsync($"/suggestions?view=recent&tags=madeUpTagSlug&{search}");
        Assert.Equal(HttpStatusCode.OK, unknownTag.StatusCode);
        var unknownTagHtml = await unknownTag.Content.ReadAsStringAsync();
        Assert.DoesNotContain("madeUpTagSlug", unknownTagHtml);
        Assert.Contains("Anonymous rendering test suggestion", unknownTagHtml);
    }

    [Fact]
    public async Task HiddenSuggestionIsNotRevealedOrReportable()
    {
        var (author, _) = await CreateUser(null);
        var (reporter, reporterSession) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Secret hidden test suggestion");
        suggestion.Hidden = true;
        await database.SaveChangesAsync();

        using var anonymous = app.GetTestClient();

        // A wrong slug must not redirect to the real slug (which would reveal the title)
        var wrongSlug = await anonymous.GetAsync($"/suggestions/{suggestion.Id}/wrong");
        Assert.Equal(HttpStatusCode.NotFound, wrongSlug.StatusCode);
        Assert.DoesNotContain(suggestion.Slug, await wrongSlug.Content.ReadAsStringAsync());

        using var client = CreateClient(reporter, reporterSession);
        var response = await client.PostAsync("/suggestions/report", Form(("csrf", Csrf),
            ("target", nameof(UserReportTarget.Suggestion)), ("targetId", suggestion.Id.ToString()),
            ("suggestionId", suggestion.Id.ToString()), ("reason", "Spam")));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await database.UserReports.AnyAsync(r => r.ReporterUserId == reporter.Id));
    }

    [Fact]
    public async Task VotingAndCommentingWithForms()
    {
        var (author, _) = await CreateUser(null);
        var (voter, session) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Form voting test suggestion");

        using var client = CreateClient(voter, session);

        var page = await client.GetStringAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}");
        Assert.Contains($"value=\"{Csrf}\"", page);

        var vote = await client.PostAsync($"/suggestions/{suggestion.Id}/vote",
            Form(("csrf", Csrf), ("returnTo", "http://localhost/suggestions/?view=recent")));
        Assert.Equal(HttpStatusCode.SeeOther, vote.StatusCode);
        Assert.Equal("http://localhost/suggestions/?view=recent", vote.Headers.Location?.ToString());
        Assert.True(await database.SuggestionVotes.AnyAsync(v =>
            v.SuggestionId == suggestion.Id && v.UserId == voter.Id));

        // Return URLs to other sites are not allowed
        var unvote = await client.PostAsync($"/suggestions/{suggestion.Id}/vote",
            Form(("csrf", Csrf), ("returnTo", "https://example.com/")));
        Assert.Equal(HttpStatusCode.SeeOther, unvote.StatusCode);
        Assert.StartsWith("http://localhost/suggestions/", unvote.Headers.Location?.ToString());

        var comment = await client.PostAsync($"/suggestions/{suggestion.Id}/comments",
            Form(("csrf", Csrf), ("text", "A **bold** comment")));
        Assert.Equal(HttpStatusCode.SeeOther, comment.StatusCode);
        Assert.Contains("#comment-", comment.Headers.Location?.ToString());

        page = await client.GetStringAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}");
        Assert.Contains("<strong>bold</strong>", page);

        var badCsrf = await client.PostAsync($"/suggestions/{suggestion.Id}/vote", Form(("csrf", "wrong")));
        Assert.Equal(HttpStatusCode.BadRequest, badCsrf.StatusCode);
    }

    [Fact]
    public async Task JsonVoteToggle()
    {
        var (author, _) = await CreateUser(null);
        var (voter, session) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "JSON voting test suggestion");

        using var client = CreateClient(voter, session);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");

        var response = await client.PostAsync($"/suggestions/{suggestion.Id}/vote", Form(("csrf", Csrf)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("toggledOn").GetBoolean());
        Assert.Equal(2, json.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task RestrictedUserGetsErrorPage()
    {
        var (author, _) = await CreateUser(null);
        var (restricted, session) = await CreateUser(GroupType.RestrictedUser);
        var suggestion = await CreateSuggestion(author, "Restricted comment test suggestion");

        using var client = CreateClient(restricted, session);

        var page = await client.GetStringAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}");
        Assert.Contains("not allowed to comment", page);

        var response = await client.PostAsync($"/suggestions/{suggestion.Id}/comments",
            Form(("csrf", Csrf), ("text", "Should not work")));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("not allowed to comment", await response.Content.ReadAsStringAsync());
        Assert.False(await database.SuggestionComments.AnyAsync(c => c.SuggestionId == suggestion.Id));
    }

    [Fact]
    public async Task NewSuggestionShowsSimilarBeforePosting()
    {
        var (author, session) = await CreateUser(null);
        var unique = $"zqx{Guid.NewGuid():N}"[..14];
        await CreateSuggestion(author, $"Existing {unique} suggestion");

        using var client = CreateClient(author, session);

        var preview = await client.PostAsync("/suggestions/new",
            Form(("csrf", Csrf), ("title", $"My {unique} idea"), ("description", "Text"), ("action", "preview")));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var html = await preview.Content.ReadAsStringAsync();
        Assert.Contains("Similar suggestions already exist", html);
        Assert.Contains($"Existing {unique} suggestion", html);

        var submit = await client.PostAsync("/suggestions/new",
            Form(("csrf", Csrf), ("title", $"My {unique} idea"), ("description", "Text"), ("action", "submit")));
        Assert.Equal(HttpStatusCode.SeeOther, submit.StatusCode);
        Assert.True(await database.Suggestions.AnyAsync(s => s.Title == $"My {unique} idea"));
    }

    [Fact]
    public async Task SimilarSuggestionsFragmentRefreshes()
    {
        var (author, session) = await CreateUser(null);
        var unique = $"zqx{Guid.NewGuid():N}"[..14];
        await CreateSuggestion(author, $"Existing {unique} suggestion");

        using (var anonymous = app.GetTestClient())
        {
            var response = await anonymous.GetAsync($"/suggestions/new/similar?title={unique}");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var client = CreateClient(author, session);

        var html = await client.GetStringAsync($"/suggestions/new/similar?title=My%20{unique}%20idea");
        Assert.Contains("Similar suggestions already exist", html);
        Assert.Contains($"Existing {unique} suggestion", html);
        Assert.DoesNotContain("<html", html);

        var noMatches = await client.GetStringAsync("/suggestions/new/similar?title=");
        Assert.DoesNotContain("Similar suggestions already exist", noMatches);
    }

    [Fact]
    public async Task LoginHandoffToSuggestionsDomain()
    {
        const string domain = "suggestions.test";
        var store = new Dictionary<string, RedisValue>();
        var redisDatabase = Substitute.For<IDatabase>();
        redisDatabase.StringSetAsync(new RedisKey("key"), new RedisValue("value"), TimeSpan.Zero)
            .ReturnsForAnyArgs(call =>
            {
                store[call.ArgAt<RedisKey>(0).ToString()] = call.ArgAt<RedisValue>(1);
                return true;
            });
        redisDatabase.StringGetDeleteAsync(default).ReturnsForAnyArgs(call =>
            store.Remove(call.ArgAt<RedisKey>(0).ToString(), out var value) ? value : RedisValue.Null);
        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(redisDatabase);

        await using var domainApp = await CreateApp(domain, redis);
        var (user, session) = await CreateUser(null);

        using var client = domainApp.GetTestClient();

        // Start on the suggestions domain
        using var start = new HttpRequestMessage(HttpMethod.Get,
            $"http://{domain}/auth/login?return=" + Uri.EscapeDataString($"http://{domain}/roadmap"));
        var startResponse = await client.SendAsync(start);
        Assert.Equal(HttpStatusCode.Redirect, startResponse.StatusCode);
        var nonceCookie = startResponse.Headers.GetValues(HeaderNames.SetCookie)
            .Single(c => c.StartsWith(SuggestionLoginHandoff.NonceCookieName)).Split(';')[0];
        var handoffUrl = startResponse.Headers.Location!.ToString();
        Assert.StartsWith("http://localhost/suggestions-auth/handoff?nonce=", handoffUrl);

        // The main site creates the token for the logged-in session
        using var handoff = new HttpRequestMessage(HttpMethod.Get, handoffUrl);
        handoff.Headers.Add(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={session.Id}:{user.Id}");
        var handoffResponse = await client.SendAsync(handoff);
        Assert.Equal(HttpStatusCode.Redirect, handoffResponse.StatusCode);
        var callbackUrl = handoffResponse.Headers.Location!.ToString();
        Assert.StartsWith($"http://{domain}/auth/callback?token=", callbackUrl);

        // Without the nonce cookie (for example another person opening the link) the login doesn't work
        using var stolen = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(stolen)).StatusCode);

        // Get a new token as the failed attempt consumed it
        using var handoff2 = new HttpRequestMessage(HttpMethod.Get, handoffUrl);
        handoff2.Headers.Add(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={session.Id}:{user.Id}");
        callbackUrl = (await client.SendAsync(handoff2)).Headers.Location!.ToString();

        using var callback = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        callback.Headers.Add(HeaderNames.Cookie, nonceCookie);
        var callbackResponse = await client.SendAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, callbackResponse.StatusCode);
        Assert.Equal($"http://{domain}/roadmap", callbackResponse.Headers.Location?.ToString());
        Assert.Contains(callbackResponse.Headers.GetValues(HeaderNames.SetCookie),
            c => Uri.UnescapeDataString(c).StartsWith($"{AppInfo.SessionCookieName}={session.Id}:{user.Id}"));

        // And the token can't be reused
        using var reused = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        reused.Headers.Add(HeaderNames.Cookie, nonceCookie);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(reused)).StatusCode);
    }

    [Fact]
    public async Task MentionsLinkToMainSiteOnSuggestionsDomain()
    {
        const string domain = "suggestions.test";
        await using var domainApp = await CreateApp(domain, null);

        var (author, _) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Mention rendering test suggestion");
        suggestion.RawMarkdown = "Thanks @SomeDeveloper for the idea";
        await database.SaveChangesAsync();

        using var client = domainApp.GetTestClient();
        var page = await client.GetAsync($"http://{domain}/{suggestion.Id}/{suggestion.Slug}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("href=\"http://localhost/profiles/SomeDeveloper\"", html);
        Assert.DoesNotContain("href=\"/profiles/", html);
    }

    [Fact]
    public async Task FullEditorApiCreatesAndEdits()
    {
        var (user, session) = await CreateUser(null);
        var (other, otherSession) = await CreateUser(null);

        using var client = CreateClient(user, session);

        var info = await client.GetFromJsonAsync<SuggestionEditorInfo>("/api/v1/Suggestions/editorInfo");
        Assert.NotNull(info);
        Assert.True(info.CanParticipate);
        Assert.Equal("http://localhost/suggestions/", info.SuggestionsBaseUrl);

        var title = $"API created suggestion {Guid.NewGuid():N}"[..40];
        var created = await client.PostAsJsonAsync("/api/v1/Suggestions",
            new SuggestionTextDTO { Title = title, RawMarkdown = "Created through the API" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var result = await created.Content.ReadFromJsonAsync<SuggestionSaveResult>();
        Assert.NotNull(result);
        Assert.StartsWith($"http://localhost/suggestions/{result.Id}/", result.Url);

        var editRequest = new SuggestionTextDTO { Id = result.Id, Title = title + " edited", RawMarkdown = "New" };
        Assert.Equal(HttpStatusCode.OK,
            (await client.PutAsJsonAsync($"/api/v1/Suggestions/{result.Id}", editRequest)).StatusCode);

        var comment = await client.PostAsJsonAsync($"/api/v1/Suggestions/{result.Id}/comments",
            new SuggestionCommentTextDTO { SuggestionId = result.Id, RawMarkdown = "API comment" });
        var commentResult = await comment.Content.ReadFromJsonAsync<SuggestionSaveResult>();
        Assert.NotNull(commentResult);
        Assert.EndsWith($"#comment-{commentResult.Id}", commentResult.Url);

        // Other users can't edit
        using var otherClient = CreateClient(other, otherSession);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await otherClient.GetAsync($"/api/v1/Suggestions/{result.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await otherClient.PutAsJsonAsync($"/api/v1/Suggestions/{result.Id}", editRequest)).StatusCode);

        var stored = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == result.Id);
        Assert.Equal(title + " edited", stored.Title);
        Assert.Equal(1, stored.CommentCount);
    }

    [Fact]
    public async Task EditorDataDoesNotRevealPrivateTagsToAuthor()
    {
        var (author, session) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Private tag editing test suggestion");

        var unique = Guid.NewGuid().ToString("N")[..20];
        var publicTag = new SuggestionTag { Name = "public-" + unique, Slug = "public-" + unique };
        var privateTag = new SuggestionTag { Name = "private-" + unique, Slug = "private-" + unique, IsPrivate = true };
        suggestion.Tags.Add(publicTag);
        suggestion.Tags.Add(privateTag);
        await database.SaveChangesAsync();

        try
        {
            using var client = CreateClient(author, session);
            var data = await client.GetFromJsonAsync<SuggestionTextDTO>($"/api/v1/Suggestions/{suggestion.Id}");

            Assert.NotNull(data);
            Assert.Equal([publicTag.Id], data.TagIds);
        }
        finally
        {
            await database.SuggestionTags.Where(t => t.Id == publicTag.Id || t.Id == privateTag.Id)
                .ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task CommentCanBeReported()
    {
        var (author, authorSession) = await CreateUser(null);
        var (reporter, reporterSession) = await CreateUser(null);
        var suggestion = await CreateSuggestion(author, "Report test suggestion here");

        using var authorClient = CreateClient(author, authorSession);
        await authorClient.PostAsync($"/suggestions/{suggestion.Id}/comments",
            Form(("csrf", Csrf), ("text", "Spammy comment")));
        var comment = await database.SuggestionComments.AsNoTracking()
            .SingleAsync(c => c.SuggestionId == suggestion.Id);

        using var client = CreateClient(reporter, reporterSession);
        var page = await client.GetStringAsync($"/suggestions/{suggestion.Id}/{suggestion.Slug}");
        Assert.Contains("Send report to moderators", page);
        Assert.Contains($"name=\"target\" value=\"{nameof(UserReportTarget.SuggestionComment)}\"", page);

        // Only suggestion content can be reported through the form
        var invalid = await client.PostAsync("/suggestions/report", Form(("csrf", Csrf),
            ("target", nameof(UserReportTarget.TranslationComment)), ("targetId", comment.Id.ToString()),
            ("suggestionId", suggestion.Id.ToString()), ("reason", "Spam")));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var response = await client.PostAsync("/suggestions/report", Form(("csrf", Csrf),
            ("target", nameof(UserReportTarget.SuggestionComment)),
            ("targetId", comment.Id.ToString()), ("suggestionId", suggestion.Id.ToString()), ("reason", "Spam")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("report has been sent", await response.Content.ReadAsStringAsync());

        try
        {
            var report = await database.UserReports.AsNoTracking().SingleAsync(r =>
                r.Target == UserReportTarget.SuggestionComment && r.TargetId == comment.Id);
            Assert.Equal(author.Id, report.TargetUserId);
            Assert.Equal("Spammy comment", report.ContentSnapshot);
            Assert.Contains($"#comment-{comment.Id}", report.ContentPath);
        }
        finally
        {
            await database.UserReports.Where(r => r.ReporterUserId == reporter.Id).ExecuteDeleteAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await database.Suggestions.Where(s => s.AuthorId != null && createdUsers.Contains(s.AuthorId.Value))
            .ExecuteDeleteAsync();
        await database.LogEntries.Where(l => l.TargetUserId != null && createdUsers.Contains(l.TargetUserId.Value))
            .ExecuteDeleteAsync();
        await database.Sessions.Where(s => createdUsers.Contains(s.UserId!.Value)).ExecuteDeleteAsync();
        await database.UserContributionCounts.Where(c => createdUsers.Contains(c.UserId)).ExecuteDeleteAsync();
        await database.Users.Where(u => createdUsers.Contains(u.Id)).ExecuteDeleteAsync();

        await scope.DisposeAsync();
        await app.DisposeAsync();
    }

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] values)
    {
        return new FormUrlEncodedContent(values.Select(v => new KeyValuePair<string, string>(v.Key, v.Value)));
    }

    private async Task<WebApplication> CreateApp(string? suggestionsDomain, IConnectionMultiplexer? redis)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SuggestionsController).Assembly.GetName().Name,
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["BaseUrl"] = "http://localhost/";
        builder.Configuration["Suggestions:Domain"] = suggestionsDomain;
        var connection = fixture.GetConnectionStringForAdditionalDatabase();
        builder.Services.AddDbContextPool<ApplicationDbContext>(options =>
            options.UseNpgsql(connection).UseSnakeCaseNamingConvention());
        builder.Services.AddDbContext<NotificationsEnabledDb>(options =>
            options.UseNpgsql(connection).UseSnakeCaseNamingConvention());
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(SuggestionsController).Assembly);
        builder.Services.AddRazorPages();
        builder.Services.AddSingleton(Substitute.For<IModelUpdateNotificationSender>());
        builder.Services.AddSingleton<CustomMemoryCache>();
        builder.Services.AddScoped<CookieOnlyBasicAuthenticationMiddleware>();
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultForbidScheme = "forbidScheme";
            options.AddScheme<MyForbidHandler>("forbidScheme", "Handle Forbidden");
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<SuggestionPageCache>();
        builder.Services.AddSingleton(new SuggestionLoginHandoff(NullLogger<SuggestionLoginHandoff>.Instance, redis));
        builder.Services.AddScoped<SuggestionDailyLimits>();
        builder.Services.AddScoped<SuggestionNotifier>();
        builder.Services.AddScoped<UserReportCreator>();
        builder.Services.AddScoped<SuggestionService>();
        builder.Services.AddSingleton(Substitute.For<IBackgroundJobClient>());
        builder.Services.AddSingleton<HtmlSanitizerService>();
        builder.Services.AddSingleton(Substitute.For<IMediaLinkConverter>());
        builder.Services.AddSingleton<IMarkdownBbCodeService, MarkdownBbCodeService>();
        builder.Services.AddSingleton<MarkdownService>();

        var generator = Substitute.For<ITokenGenerator>();
        generator.GenerateCSRFToken(Arg.Any<User?>()).Returns(Csrf);
        builder.Services.AddSingleton(generator);
        var verifier = Substitute.For<ITokenVerifier>();
        verifier.IsValidCSRFToken(Csrf, Arg.Any<User?>(), Arg.Any<bool>()).Returns(true);
        builder.Services.AddSingleton(verifier);

        var newApp = builder.Build();
        newApp.UseMiddleware<SuggestionsHostMiddleware>();
        newApp.UseRouting();
        newApp.UseMiddleware<CookieOnlyBasicAuthenticationMiddleware>();
        newApp.MapControllers();
        await newApp.StartAsync();
        return newApp;
    }

    private HttpClient CreateClient(User user, Session session)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add(HeaderNames.Cookie, $"{AppInfo.SessionCookieName}={session.Id}:{user.Id}");
        return client;
    }

    private async Task<(User User, Session Session)> CreateUser(GroupType? group)
    {
        var id = Guid.NewGuid().ToString("N");
        var user = new User($"suggestion-{id}@example.com", $"s{id}"[..20])
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };

        if (group != null)
            user.Groups.Add(await database.UserGroups.SingleAsync(g => g.Id == group.Value));

        var session = new Session
        {
            UserId = user.Id,
            User = user,
            CachedUserGroups = user.ProcessGroupDataFromLoadedGroups(),
        };

        database.Sessions.Add(session);
        await database.SaveChangesAsync();
        createdUsers.Add(user.Id);
        return (user, session);
    }

    private async Task<Suggestion> CreateSuggestion(User author, string title)
    {
        var suggestion = new Suggestion
        {
            Title = title,
            Slug = SuggestionRoutes.GenerateSlug(title),
            RawMarkdown = "Some description",
            AuthorId = author.Id,
            VoteCount = 1,
        };

        suggestion.Votes.Add(new SuggestionVote { UserId = author.Id });
        await database.Suggestions.AddAsync(suggestion);
        await database.SaveChangesAsync();
        return suggestion;
    }
}
