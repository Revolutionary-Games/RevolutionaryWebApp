namespace RevolutionaryWebApp.Server.Tests.Services.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Server.Services.FiderImport;
using Server.Services.Suggestions;
using Shared.Models.Enums;
using Xunit;

public class FiderImportTests
{
    private const string Null = "\\N";
    private const string BlobTime = "2026-12-14 19:14:17+00";

    private static readonly string Dump = string.Concat(
        Table("users", "id, name, email, tenant_id, created_at, role, status",
            ["1", "Alice", "alice@example.com", "1", "2020-01-01 10:00:00+00", "3", "1"],
            ["2", "Bob *the* builder", "bob@example.com", "1", "2020-01-02 10:00:00+00", "1", "1"],
            ["3", "Other tenant", "other@example.com", "2", "2020-01-02 10:00:00+00", "1", "1"]),
        Table("tenants", "id, name, subdomain, welcome_message",
            ["1", "Thrive Suggestions", "default", "Welcome!\\n\\nRules"],
            ["2", "Other", "other", Null]),
        Table("tags", "id, tenant_id, name, slug, color, is_public, created_at",
            ["5", "1", "Microbe Stage", "microbe-stage", "36C99A", "t", "2020-01-01 10:00:00+00"]),
        Table("posts", "id, title, description, tenant_id, user_id, created_at, number, slug, status, response, " +
            "response_user_id, response_date, original_id",
            [
                "10", "Rooting into chunks", "Add a drill\\nSee: ![](fider-image:attachments/abc.png)", "1", "2",
                "2026-12-14 19:14:17.866021+00", "881", "rooting-into-chunks", "0", Null, Null, Null, Null,
            ],
            [
                "11", "Duplicate thing", "Same idea", "1", "1", "2026-12-15 19:14:17+00", "882", "duplicate-thing",
                "5", "Duplicate", "1", "2026-12-15 20:00:00+00", "10",
            ],
            [
                "12", "Other tenant post", "text", "2", "3", "2026-12-15 19:14:17+00", "1", "other", "0", Null, Null,
                Null, Null,
            ]),
        Table("post_votes", "user_id, post_id, created_at, tenant_id",
            ["2", "10", "2026-12-14 19:14:17+00", "1"],
            ["1", "10", "2026-12-14 20:14:17+00", "1"]),
        Table("post_tags", "tag_id, post_id, created_at, created_by_id, tenant_id",
            ["5", "10", "2026-12-14 20:14:17+00", "1", "1"]),
        Table("comments", "id, content, post_id, user_id, created_at, tenant_id, edited_at, edited_by_id, " +
            "deleted_at, deleted_by_id",
            ["100", "Nice idea", "10", "1", "2026-12-14 21:00:00+00", "1", Null, Null, Null, Null],
            ["101", "Removed", "10", "2", "2026-12-14 22:00:00+00", "1", Null, Null, "2026-12-14 23:00:00+00", "1"]),
        Table("reactions", "id, emoji, comment_id, user_id, created_on",
            ["1", "\U0001F44D", "100", "2", "2026-12-14 21:30:00+00"],
            ["2", "\u2764\uFE0F", "100", "1", "2026-12-14 21:31:00+00"]),
        Table("post_subscribers", "user_id, post_id, created_at, updated_at, status, tenant_id",
            ["2", "10", "2026-12-14 19:14:17+00", "2026-12-14 19:14:17+00", "1", "1"],
            ["1", "10", "2026-12-14 19:14:17+00", "2026-12-14 19:14:17+00", "0", "1"]),
        Table("blobs", "id, key, tenant_id, size, content_type, file, created_at, modified_at",
            ["1", "attachments/abc.png", "1", "4", "image/png", "\\\\x89504e47", BlobTime, BlobTime]));

    [Fact]
    public async Task DumpIsLoadedForTheMainTenant()
    {
        var dump = await FiderDump.Load(new StringReader(Dump), CancellationToken.None);

        Assert.Equal(2, dump.Users.Count);
        Assert.Equal("Welcome!\n\nRules", dump.WelcomeMessage);
        Assert.Equal(2, dump.Posts.Count);
        Assert.Equal(881, dump.Posts[0].Number);
        Assert.Equal("Add a drill\nSee: ![](fider-image:attachments/abc.png)", dump.Posts[0].Description);
        Assert.Null(dump.Posts[0].Response);
        Assert.Equal(10, dump.Posts[1].OriginalId);
        Assert.Equal(2, dump.Votes.Count);
        Assert.Single(dump.Tags);
        Assert.Single(dump.PostTags);
        Assert.Equal(2, dump.Comments.Count);
        Assert.NotNull(dump.Comments.Single(c => c.Id == 101).DeletedAt);
        Assert.Equal(2, dump.Reactions.Count);
        Assert.Single(dump.Subscriptions, s => s.Subscribed);
        Assert.Equal([0x89, 0x50, 0x4e, 0x47], dump.Blobs["attachments/abc.png"].Data);
        Assert.Equal(new DateTime(2026, 12, 14, 19, 14, 17, 866, DateTimeKind.Utc).AddTicks(210),
            dump.Posts[0].CreatedAt);
    }

    [Theory]
    [InlineData(0, SuggestionStatus.Open)]
    [InlineData(1, SuggestionStatus.Started)]
    [InlineData(2, SuggestionStatus.Completed)]
    [InlineData(3, SuggestionStatus.Declined)]
    [InlineData(4, SuggestionStatus.Planned)]
    [InlineData(5, SuggestionStatus.Duplicate)]
    [InlineData(6, null)]
    public void StatusesAreMapped(int fider, SuggestionStatus? expected)
    {
        Assert.Equal(expected, FiderDump.MapStatus(fider));
    }

    [Fact]
    public void ImportedAuthorNoticeEscapesName()
    {
        var text = FiderImportText.WithImportedAuthorNotice("Bob *the* builder", "Content");

        Assert.Equal(
            "*Originally posted by **Bob \\*the\\* builder** on the old suggestions site (imported).*\n\nContent",
            text);
    }

    [Fact]
    public void ImagesAreConvertedAndUnreferencedAttachmentsAppended()
    {
        var links = new Dictionary<string, string>
        {
            ["attachments/abc.png"] = "media:png:1111",
            ["attachments/extra.jpg"] = "media:jpg:2222",
        };

        var converted = FiderImportText.ConvertImages("See: ![](fider-image:attachments/abc.png)",
            ["attachments/abc.png", "attachments/extra.jpg", "attachments/missing.png"], links);

        Assert.Equal("See: ![](media:png:1111)\n\n![image](media:jpg:2222)", converted);
    }

    [Theory]
    [InlineData("👍", CommentReaction.ThumbsUp)]
    [InlineData("❤️", CommentReaction.Heart)]
    [InlineData("❤", CommentReaction.Heart)]
    [InlineData("👀", CommentReaction.Eyes)]
    [InlineData("🦀", null)]
    public void ReactionEmojiAreMapped(string emoji, CommentReaction? expected)
    {
        Assert.Equal(expected, CommentReactionExtensions.FromEmoji(emoji));
    }

    [Theory]
    [InlineData("organelle drills", "'organelle':* & 'drills':*")]
    [InlineData("a: bc's!", "'bc':*")]
    [InlineData("   ", null)]
    [InlineData("'); DROP TABLE x; --", "'drop':* & 'table':*")]
    public void SearchQueriesAreSanitized(string input, string? expected)
    {
        Assert.Equal(expected, SuggestionQueries.BuildTextSearchQuery(input));
    }

    [Fact]
    public void AllReactionsHaveEmojiThatRoundTrip()
    {
        foreach (var reaction in CommentReactionExtensions.AllReactions)
            Assert.Equal(reaction, CommentReactionExtensions.FromEmoji(reaction.GetEmoji()));

        Assert.Equal(Enum.GetValues<CommentReaction>().Length, CommentReactionExtensions.AllReactions.Count);
        Assert.True(CommentReactionExtensions.AllReactions.Select(r => r.GetEmoji()).Distinct().Count() ==
            CommentReactionExtensions.AllReactions.Count);
    }

    /// <summary>
    ///   Creates a table data block in the pg_dump COPY format
    /// </summary>
    private static string Table(string name, string columns, params string[][] rows)
    {
        return $"COPY public.{name} ({columns}) FROM stdin;\n" +
            string.Concat(rows.Select(row => string.Join('\t', row) + "\n")) + "\\.\n\n";
    }
}
