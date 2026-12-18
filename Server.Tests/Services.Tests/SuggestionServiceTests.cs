namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Models;
using Server.Models.Suggestions;
using Server.Services;
using Server.Services.FiderImport;
using Server.Services.Suggestions;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Models.Suggestions;
using Xunit;

public sealed class SuggestionServiceTests : IClassFixture<RealUnitTestDatabaseFixture>, IAsyncDisposable
{
    private readonly RealUnitTestDatabaseFixture fixture;
    private readonly NotificationsEnabledDb database;
    private readonly SuggestionService service;
    private readonly List<long> createdUsers = new();

    public SuggestionServiceTests(RealUnitTestDatabaseFixture fixture)
    {
        this.fixture = fixture;
        database = CreateDatabase();
        service = CreateService(database);
    }

    [Fact]
    public async Task CreatingSuggestionAddsAuthorVoteSubscriptionAndChargesContribution()
    {
        var user = await CreateUser(GroupType.User);

        var result = await service.CreateSuggestion(user, "  A nice suggestion title  ", "Some *text*", [],
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        var suggestion = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == result.ResourceId);
        Assert.Equal("A nice suggestion title", suggestion.Title);
        Assert.Equal("a-nice-suggestion-title", suggestion.Slug);
        Assert.Equal(user.Id, suggestion.AuthorId);
        Assert.Equal(1, suggestion.VoteCount);
        Assert.True(suggestion.TrendingScore > 0);
        Assert.True(await database.SuggestionVotes.AnyAsync(v =>
            v.SuggestionId == suggestion.Id && v.UserId == user.Id));
        Assert.True(await database.SuggestionSubscriptions.AnyAsync(s =>
            s.SuggestionId == suggestion.Id && s.UserId == user.Id));

        var contribution = await database.UserContributionCounts.AsNoTracking().SingleAsync(c => c.UserId == user.Id);
        Assert.Equal(AppInfo.SuggestionCreateContribution, contribution.CurrentContribution);
    }

    [Fact]
    public async Task RestrictedUserCannotParticipate()
    {
        var restricted = await CreateUser(GroupType.RestrictedUser);
        var author = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(author);

        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.CreateSuggestion(restricted, "Restricted suggestion", string.Empty, [],
                CancellationToken.None)).Status);
        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.ToggleVote(restricted, suggestionId, CancellationToken.None)).Status);
        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.AddComment(restricted, suggestionId, "Hello", CancellationToken.None)).Status);
    }

    [Fact]
    public async Task VoteToggleUpdatesCountAndClosedSuggestionsCantBeVoted()
    {
        var author = await CreateUser(GroupType.User);
        var voter = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(author);

        var voted = await service.ToggleVote(voter, suggestionId, CancellationToken.None);
        Assert.True(voted.Succeeded);
        Assert.True(voted.ToggledOn);
        Assert.Equal(2, voted.Count);

        var unvoted = await service.ToggleVote(voter, suggestionId, CancellationToken.None);
        Assert.False(unvoted.ToggledOn);
        Assert.Equal(1, unvoted.Count);

        await database.Suggestions.Where(s => s.Id == suggestionId).ExecuteUpdateAsync(update =>
            update.SetProperty(s => s.Status, SuggestionStatus.Completed));

        Assert.Equal(SuggestionOperationStatus.Invalid,
            (await service.ToggleVote(voter, suggestionId, CancellationToken.None)).Status);

        // Removing an existing vote is still allowed
        Assert.True((await service.ToggleVote(author, suggestionId, CancellationToken.None)).Succeeded);
    }

    [Fact]
    public async Task DailyVoteLimitIsEnforced()
    {
        var author = await CreateUser(GroupType.Admin);
        var voter = await CreateUser(GroupType.User);

        var ids = new List<long>();
        for (int i = 0; i <= AppInfo.MaxSuggestionVotesPerDay; ++i)
            ids.Add(await CreateSuggestionDirectly(author));

        for (int i = 0; i < AppInfo.MaxSuggestionVotesPerDay; ++i)
        {
            var result = await service.ToggleVote(voter, ids[i], CancellationToken.None);
            Assert.True(result.Succeeded, result.Message);
        }

        var limited = await service.ToggleVote(voter, ids[^1], CancellationToken.None);
        Assert.Equal(SuggestionOperationStatus.LimitReached, limited.Status);
        Assert.Contains("come back tomorrow", limited.Message);
    }

    [Fact]
    public async Task DailySuggestionLimitIsEnforced()
    {
        var user = await CreateUser(GroupType.User);

        for (int i = 0; i < AppInfo.MaxSuggestionsPerDay; ++i)
        {
            var result = await service.CreateSuggestion(user, $"Limit test suggestion {i}", string.Empty, [],
                CancellationToken.None);
            Assert.True(result.Succeeded, result.Message);
        }

        var limited = await service.CreateSuggestion(user, "One suggestion too many", string.Empty, [],
            CancellationToken.None);
        Assert.Equal(SuggestionOperationStatus.LimitReached, limited.Status);
        Assert.Contains("come back tomorrow", limited.Message);
    }

    [Fact]
    public async Task DailyCommentLimitIsEnforced()
    {
        var user = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(user);

        for (int i = 0; i < AppInfo.MaxSuggestionCommentsPerDay; ++i)
        {
            var result = await service.AddComment(user, suggestionId, $"Comment {i}", CancellationToken.None);
            Assert.True(result.Succeeded, result.Message);
        }

        var limited = await service.AddComment(user, suggestionId, "One comment too many", CancellationToken.None);
        Assert.Equal(SuggestionOperationStatus.LimitReached, limited.Status);
        Assert.Contains("come back tomorrow", limited.Message);
        Assert.Equal(AppInfo.MaxSuggestionCommentsPerDay, await CommentCount(suggestionId));
    }

    [Fact]
    public async Task ExhaustedContributionBudgetBlocksComments()
    {
        var user = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(user);

        await database.UserContributionCounts.Where(c => c.UserId == user.Id).ExecuteUpdateAsync(update =>
            update.SetProperty(c => c.CurrentContribution, c => c.ContributionLimit));

        var result = await service.AddComment(user, suggestionId, "Comment text", CancellationToken.None);
        Assert.Equal(SuggestionOperationStatus.LimitReached, result.Status);
        Assert.Equal(UserContributionBudget.LimitReachedMessage, result.Message);
    }

    [Fact]
    public async Task CommentsAreCountedAndOwnershipIsChecked()
    {
        var author = await CreateUser(GroupType.User);
        var other = await CreateUser(GroupType.User);
        var developer = await CreateUser(GroupType.Developer);
        var suggestionId = await CreateSuggestion(author);

        var comment = await service.AddComment(other, suggestionId, "  First comment ", CancellationToken.None);
        Assert.True(comment.Succeeded, comment.Message);
        Assert.Equal(1, await CommentCount(suggestionId));
        Assert.True(await database.SuggestionSubscriptions.AnyAsync(s =>
            s.SuggestionId == suggestionId && s.UserId == other.Id));

        var stored = await database.SuggestionComments.AsNoTracking().SingleAsync(c => c.Id == comment.ResourceId);
        Assert.Equal("First comment", stored.RawMarkdown);

        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.EditComment(author, stored.Id, "Changed", CancellationToken.None)).Status);
        Assert.True((await service.EditComment(other, stored.Id, "Changed", CancellationToken.None)).Succeeded);

        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.DeleteComment(author, stored.Id, CancellationToken.None)).Status);
        Assert.True((await service.DeleteComment(developer, stored.Id, CancellationToken.None)).Succeeded);
        Assert.Equal(0, await CommentCount(suggestionId));
    }

    [Fact]
    public async Task ReactionsToggle()
    {
        var author = await CreateUser(GroupType.User);
        var reactor = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(author);
        var comment = await service.AddComment(author, suggestionId, "React to this", CancellationToken.None);

        var added = await service.ToggleReaction(reactor, comment.ResourceId!.Value, CommentReaction.Heart,
            CancellationToken.None);
        Assert.True(added.ToggledOn);
        Assert.Equal(1, added.Count);

        var other = await service.ToggleReaction(author, comment.ResourceId.Value, CommentReaction.Heart,
            CancellationToken.None);
        Assert.Equal(2, other.Count);

        var removed = await service.ToggleReaction(reactor, comment.ResourceId.Value, CommentReaction.Heart,
            CancellationToken.None);
        Assert.False(removed.ToggledOn);
        Assert.Equal(1, removed.Count);
    }

    [Fact]
    public async Task MarkingDuplicateMergesVotesAndRequiresDeveloper()
    {
        var author = await CreateUser(GroupType.User);
        var voter = await CreateUser(GroupType.User);
        var developer = await CreateUser(GroupType.Developer);
        var original = await CreateSuggestion(author);
        var duplicate = await CreateSuggestion(author);
        await service.ToggleVote(voter, duplicate, CancellationToken.None);

        var request = new SuggestionManageRequest
        {
            Status = SuggestionStatus.Duplicate,
            DuplicateOfId = original,
            ResponseMarkdown = "Duplicate of an older suggestion",
        };

        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.Manage(author, duplicate, request, CancellationToken.None)).Status);

        var result = await service.Manage(developer, duplicate, request, CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);

        var updated = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == duplicate);
        Assert.Equal(SuggestionStatus.Duplicate, updated.Status);
        Assert.Equal(original, updated.DuplicateOfId);
        Assert.Equal(developer.Id, updated.RespondedById);

        // Author's vote was already there, the other voter is added
        var originalSuggestion = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == original);
        Assert.Equal(2, originalSuggestion.VoteCount);

        Assert.Equal(SuggestionOperationStatus.Invalid, (await service.Manage(developer, original,
            new SuggestionManageRequest { Status = SuggestionStatus.Duplicate, DuplicateOfId = duplicate },
            CancellationToken.None)).Status);
    }

    [Fact]
    public async Task TrendingScoresAndSearchWork()
    {
        var author = await CreateUser(GroupType.User);
        var unique = $"zyxtrend{Guid.NewGuid():N}"[..20];
        var result = await service.CreateSuggestion(author, $"Organelle {unique} improvements",
            "Better membranes", [], CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);

        await service.UpdateTrendingScores(CancellationToken.None);

        var score = await database.Suggestions.Where(s => s.Id == result.ResourceId).Select(s => s.TrendingScore)
            .SingleAsync();
        Assert.Equal(SuggestionService.CalculateTrendingScore(1, 0, 1, TimeSpan.Zero), score, 2);

        var found = await SuggestionQueries.List(database, new SuggestionListQuery
        {
            Search = $"organelles {unique}",
        }, null, CancellationToken.None);

        Assert.Contains(found.Items, s => s.Id == result.ResourceId);
        Assert.Equal(0, found.Page);
        Assert.Equal(1, found.PageCount);

        var similar = await SuggestionQueries.FindSimilar(database, $"{unique} something", null, 5,
            CancellationToken.None);
        Assert.Contains(similar, s => s.Id == result.ResourceId);
    }

    [Fact]
    public async Task CommentsNotifySubscribersAndMentions()
    {
        var author = await CreateUser(GroupType.User);
        var commenter = await CreateUser(GroupType.User);
        var mentioned = await CreateUser(GroupType.User);
        var suggestionId = await CreateSuggestion(author);

        var result = await service.AddComment(commenter, suggestionId,
            $"Hey @{mentioned.UserName} and @{author.UserName}, what do you think?", CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);

        var authorNotifications = await database.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == author.Id).ToListAsync();
        var mentionedNotifications = await database.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == mentioned.Id).ToListAsync();

        // The author is subscribed and also mentioned, but gets only one notification
        var authorNotification = Assert.Single(authorNotifications);
        Assert.Equal(UserNotificationType.SuggestionMention, authorNotification.Type);
        Assert.Contains($"#comment-{result.ResourceId}", authorNotification.TargetPath);

        Assert.Equal(UserNotificationType.SuggestionMention, Assert.Single(mentionedNotifications).Type);
        Assert.False(await database.UserNotifications.AnyAsync(n => n.UserId == commenter.Id));
    }

    [Fact]
    public async Task MarkingDuplicateMovesImportedVotes()
    {
        var author = await CreateUser(GroupType.User);
        var developer = await CreateUser(GroupType.Developer);
        var original = await CreateSuggestion(author);
        var duplicate = await CreateSuggestion(author);
        await database.Suggestions.Where(s => s.Id == duplicate)
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.ImportedVoteCount, 5));

        var request = new SuggestionManageRequest
        {
            Status = SuggestionStatus.Duplicate,
            DuplicateOfId = original,
        };

        Assert.True((await service.Manage(developer, duplicate, request, CancellationToken.None)).Succeeded);

        var originalSuggestion = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == original);
        Assert.Equal(5, originalSuggestion.ImportedVoteCount);
        Assert.Equal(6, originalSuggestion.TotalVotes);

        // Changing the status back and forth doesn't count the imported votes again
        Assert.True((await service.Manage(developer, duplicate,
            new SuggestionManageRequest { Status = SuggestionStatus.Open }, CancellationToken.None)).Succeeded);
        Assert.True((await service.Manage(developer, duplicate, request, CancellationToken.None)).Succeeded);

        originalSuggestion = await database.Suggestions.AsNoTracking().SingleAsync(s => s.Id == original);
        Assert.Equal(5, originalSuggestion.ImportedVoteCount);
        Assert.Equal(0, await database.Suggestions.Where(s => s.Id == duplicate).Select(s => s.ImportedVoteCount)
            .SingleAsync());
    }

    [Fact]
    public async Task LockedCommentsCanOnlyBeAddedByDevelopers()
    {
        var author = await CreateUser(GroupType.User);
        var developer = await CreateUser(GroupType.Developer);
        var suggestionId = await CreateSuggestion(author);

        var result = await service.Manage(developer, suggestionId, new SuggestionManageRequest
        {
            Status = SuggestionStatus.Open,
            CommentsLocked = true,
        }, CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);

        Assert.Equal(SuggestionOperationStatus.Forbidden,
            (await service.AddComment(author, suggestionId, "Can I still comment?", CancellationToken.None))
            .Status);

        result = await service.AddComment(developer, suggestionId, "Locking this discussion",
            CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, await CommentCount(suggestionId));
    }

    [Fact]
    public async Task PrivateTagsAreOnlyVisibleToDevelopers()
    {
        var user = await CreateUser(GroupType.User);
        var developer = await CreateUser(GroupType.Developer);

        var name = $"private-{Guid.NewGuid():N}"[..30];
        var tag = new SuggestionTag
        {
            Name = name,
            Slug = name,
            UserSelectable = true,
            IsPrivate = true,
        };
        await database.SuggestionTags.AddAsync(tag);
        await database.SaveChangesAsync();

        try
        {
            Assert.Equal(SuggestionOperationStatus.Invalid, (await service.CreateSuggestion(user,
                "Suggestion with a private tag", string.Empty, [tag.Id], CancellationToken.None)).Status);

            var result = await service.CreateSuggestion(developer, $"Developer tagged {name}", string.Empty,
                [tag.Id], CancellationToken.None);
            Assert.True(result.Succeeded, result.Message);

            Assert.DoesNotContain(await SuggestionQueries.GetTags(database, null, CancellationToken.None),
                t => t.Id == tag.Id);
            Assert.Contains(await SuggestionQueries.GetTags(database, developer, CancellationToken.None),
                t => t.Id == tag.Id);

            var query = new SuggestionListQuery { View = SuggestionListView.Recent };
            var publicList = await SuggestionQueries.List(database, query, user, CancellationToken.None);
            var item = Assert.Single(publicList.Items, s => s.Id == result.ResourceId);
            Assert.Empty(item.Tags);

            // Filtering by a private tag doesn't reveal which suggestions have it
            var filtered = await SuggestionQueries.List(database, query with { TagSlugs = [name] }, user,
                CancellationToken.None);
            Assert.Empty(filtered.Items);

            var developerList = await SuggestionQueries.List(database, query with { TagSlugs = [name] }, developer,
                CancellationToken.None);
            Assert.Single(Assert.Single(developerList.Items).Tags);

            var page = await SuggestionQueries.LoadPage(database, result.ResourceId!.Value, user, 5,
                CancellationToken.None);
            Assert.Empty(page!.Suggestion.Tags);
        }
        finally
        {
            await database.SuggestionTags.Where(t => t.Id == tag.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task MyPostsListsOnlyOwnSuggestions()
    {
        var user = await CreateUser(GroupType.User);
        var other = await CreateUser(GroupType.User);
        var own = await CreateSuggestion(user);
        var notOwn = await CreateSuggestion(other);

        var result = await SuggestionQueries.List(database, new SuggestionListQuery
        {
            View = SuggestionListView.MyPosts,
        }, user, CancellationToken.None);

        Assert.Contains(result.Items, s => s.Id == own);
        Assert.DoesNotContain(result.Items, s => s.Id == notOwn);
        Assert.All(result.Items, s => Assert.Equal(user.Id, s.AuthorId));

        Assert.Empty((await SuggestionQueries.List(database, new SuggestionListQuery
        {
            View = SuggestionListView.MyPosts,
        }, null, CancellationToken.None)).Items);
    }

    [Fact]
    public void ExcerptsSkipImportNoticeAndImages()
    {
        var markdown = FiderImportText.WithImportedAuthorNotice("Bob",
            "Some **text** ![image](media:png:1234)\n\nmore");

        Assert.Equal("Some text more", SuggestionExcerpts.Create(markdown, "Bob"));
        Assert.Equal("abcde…", SuggestionExcerpts.Create("abcdefgh", null, 5));
    }

    [Theory]
    [InlineData(nameof(SuggestionTag.Name))]
    [InlineData(nameof(SuggestionTag.Slug))]
    [InlineData(nameof(SuggestionTag.SortOrder))]
    public void TagsCanBeSortedByAdminListColumns(string column)
    {
        var tags = new List<SuggestionTag>
        {
            new() { Name = "b", Slug = "b", SortOrder = 2 },
            new() { Name = "a", Slug = "a", SortOrder = 1 },
        }.AsQueryable();

        Assert.Equal("a", tags.OrderBy(column, SortDirection.Ascending).First().Name);
        Assert.Throws<ArgumentException>(() => tags.OrderBy(nameof(SuggestionTag.Color), SortDirection.Ascending));
    }

    [Fact]
    public void DiscordTextCannotPing()
    {
        Assert.DoesNotContain("@everyone", SuggestionNotifier.EscapeForDiscord("hello @everyone"),
            StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        await using var cleanup = CreateDatabase();

        await cleanup.Suggestions.Where(s => s.AuthorId != null && createdUsers.Contains(s.AuthorId.Value))
            .ExecuteDeleteAsync();
        await cleanup.AdminActions.Where(a => a.PerformedById != null && createdUsers.Contains(a.PerformedById.Value))
            .ExecuteDeleteAsync();
        await cleanup.LogEntries.Where(l => l.TargetUserId != null && createdUsers.Contains(l.TargetUserId.Value))
            .ExecuteDeleteAsync();
        await cleanup.UserContributionCounts.Where(c => createdUsers.Contains(c.UserId)).ExecuteDeleteAsync();
        await cleanup.UserNotifications.Where(n => createdUsers.Contains(n.UserId)).ExecuteDeleteAsync();
        await cleanup.Users.Where(u => createdUsers.Contains(u.Id)).ExecuteDeleteAsync();

        await database.DisposeAsync();
    }

    private static SuggestionService CreateService(NotificationsEnabledDb database)
    {
        var jobs = Substitute.For<IBackgroundJobClient>();
        var limits = new SuggestionDailyLimits(database, TimeProvider.System,
            NullLogger<SuggestionDailyLimits>.Instance);
        return new SuggestionService(database, limits,
            new SuggestionPageCache(NullLogger<SuggestionPageCache>.Instance), jobs,
            new SuggestionNotifier(database, jobs, new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["BaseUrl"] = "http://localhost/" }).Build()),
            TimeProvider.System,
            NullLogger<SuggestionService>.Instance);
    }

    private NotificationsEnabledDb CreateDatabase()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention().Options;

        return new NotificationsEnabledDb(options, Substitute.For<IModelUpdateNotificationSender>());
    }

    private async Task<User> CreateUser(GroupType group)
    {
        // The fixture seeds explicit IDs without advancing the user sequence
        var user = new User($"suggestion-{Guid.NewGuid():N}@example.com", $"sugg{Guid.NewGuid():N}"[..20])
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };

        var groups = group == GroupType.RestrictedUser ?
            new CachedUserGroups(GroupType.RestrictedUser) :
            new CachedUserGroups(GroupType.User, group);

        user.SetGroupsFromLauncherLinkCache(groups);
        await database.Users.AddAsync(user);
        await database.SaveChangesAsync();
        createdUsers.Add(user.Id);
        return user;
    }

    private async Task<long> CreateSuggestion(User author)
    {
        var result = await service.CreateSuggestion(author, $"Test suggestion {Guid.NewGuid():N}", "Description", [],
            CancellationToken.None);
        Assert.True(result.Succeeded, result.Message);
        return result.ResourceId!.Value;
    }

    /// <summary>
    ///   Creates a suggestion without going through the service (to not hit limits when lots are needed)
    /// </summary>
    private async Task<long> CreateSuggestionDirectly(User author)
    {
        var suggestion = new Suggestion
        {
            Title = $"Direct suggestion {Guid.NewGuid():N}",
            Slug = "direct",
            AuthorId = author.Id,
        };

        await database.Suggestions.AddAsync(suggestion);
        await database.SaveChangesAsync();
        return suggestion.Id;
    }

    private Task<int> CommentCount(long suggestionId)
    {
        return database.Suggestions.AsNoTracking().Where(s => s.Id == suggestionId).Select(s => s.CommentCount)
            .SingleAsync();
    }
}
