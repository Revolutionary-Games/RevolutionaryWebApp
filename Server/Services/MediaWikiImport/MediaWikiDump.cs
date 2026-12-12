namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
///   The data needed for importing from a MediaWiki PostgreSQL dump. Only the latest revision of each page is loaded,
///   edit history, users and other bookkeeping tables are ignored.
/// </summary>
public class MediaWikiDump
{
    private const string MainSlotRole = "main";
    private const string TextAddressPrefix = "tt:";

    public MediaWikiDump(IReadOnlyList<MediaWikiPage> pages, IReadOnlyDictionary<string, MediaWikiImage> images)
    {
        Pages = pages;
        Images = images;
    }

    public IReadOnlyList<MediaWikiPage> Pages { get; }

    /// <summary>
    ///   Uploaded images keyed by their database name (for example <c>Some_image.png</c>)
    /// </summary>
    public IReadOnlyDictionary<string, MediaWikiImage> Images { get; }

    /// <summary>
    ///   Loads the dump. This reads the file twice: first to find the latest revisions and then to read only the
    ///   text of those, which keeps memory use low even if the old wiki has a long edit history.
    /// </summary>
    public static async Task<MediaWikiDump> Load(string dumpPath, CancellationToken cancellationToken)
    {
        var pages = new List<RawPage>();
        var revisions = new Dictionary<long, (int Page, DateTime Timestamp)>();
        var slotRoles = new Dictionary<int, string>();
        var slots = new List<(long Revision, int Role, long Content)>();
        var contentModels = new Dictionary<int, string>();
        var contents = new Dictionary<long, (int Model, string Address)>();
        var redirects = new Dictionary<int, MediaWikiRedirect>();
        var images = new Dictionary<string, MediaWikiImage>(StringComparer.Ordinal);

        await PostgresDumpReader.ReadTables(dumpPath, new Dictionary<string, Action<PostgresDumpRow>>
        {
            ["page"] = row => pages.Add(new RawPage(row.GetInt("page_id"), row.GetInt("page_namespace"),
                row.Required("page_title"), row.Required("page_is_redirect") != "0", row.GetLong("page_latest"),
                row["page_content_model"])),
            ["revision"] = row =>
                revisions[row.GetLong("rev_id")] = (row.GetInt("rev_page"), row.GetTimestamp("rev_timestamp")),
            ["slot_roles"] = row => slotRoles[row.GetInt("role_id")] = row.Required("role_name"),
            ["slots"] = row => slots.Add((row.GetLong("slot_revision_id"), row.GetInt("slot_role_id"),
                row.GetLong("slot_content_id"))),
            ["content_models"] = row => contentModels[row.GetInt("model_id")] = row.Required("model_name"),
            ["content"] = row => contents[row.GetLong("content_id")] =
                (row.GetInt("content_model"), row.Required("content_address")),
            ["redirect"] = row => redirects[row.GetInt("rd_from")] = new MediaWikiRedirect(
                row.GetInt("rd_namespace"), row.Required("rd_title"),
                string.IsNullOrEmpty(row["rd_fragment"]) ? null : row["rd_fragment"],
                string.IsNullOrEmpty(row["rd_interwiki"]) ? null : row["rd_interwiki"]),
            ["image"] = row =>
            {
                var image = new MediaWikiImage(row.Required("img_name"), row.GetInt("img_width"),
                    row.GetInt("img_height"), row["img_sha1"] ?? string.Empty);
                images[image.Name] = image;
            },
        }, cancellationToken);

        if (pages.Count == 0)
            throw new FormatException("No pages found in the dump, is this a MediaWiki PostgreSQL dump?");

        // TODO: very old MediaWiki versions (before 1.31) don't have the slots / content tables and store a direct
        // rev_text_id instead. The old wiki has a new enough version, so that is not supported here.
        var mainRole = slotRoles.FirstOrDefault(r => r.Value == MainSlotRole).Key;
        if (slotRoles.Count == 0)
            throw new FormatException("Dump is missing the slot_roles table data");

        var mainSlots = slots.Where(s => s.Role == mainRole).ToDictionary(s => s.Revision, s => s.Content);

        // Figure out which text rows are needed
        var neededTexts = new Dictionary<long, long>();
        var pageTextIds = new Dictionary<int, long>();
        var pageModels = new Dictionary<int, string>();

        foreach (var page in pages)
        {
            if (!mainSlots.TryGetValue(page.LatestRevision, out var contentId) ||
                !contents.TryGetValue(contentId, out var content))
            {
                throw new FormatException(
                    $"Could not find the content of the latest revision of page {page.Namespace}:{page.Title}");
            }

            if (!content.Address.StartsWith(TextAddressPrefix, StringComparison.Ordinal))
            {
                // TODO: external storage (es:) content addresses are not supported, the old wiki didn't use them
                throw new FormatException(
                    $"Unsupported content address \"{content.Address}\" for page {page.Namespace}:{page.Title}");
            }

            var textId = long.Parse(content.Address.AsSpan(TextAddressPrefix.Length), NumberStyles.Integer,
                CultureInfo.InvariantCulture);
            neededTexts[textId] = textId;
            pageTextIds[page.Id] = textId;
            pageModels[page.Id] = contentModels.GetValueOrDefault(content.Model) ?? page.ContentModel ?? "wikitext";
        }

        var texts = new Dictionary<long, string>();

        await PostgresDumpReader.ReadTables(dumpPath, new Dictionary<string, Action<PostgresDumpRow>>
        {
            ["text"] = row =>
            {
                var id = row.GetLong("old_id");
                if (!neededTexts.ContainsKey(id))
                    return;

                var flags = (row["old_flags"] ?? string.Empty).Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                foreach (var flag in flags)
                {
                    // TODO: compressed (gzip) or external text storage is not supported. The PostgreSQL backend of
                    // the old wiki stored everything as plain utf-8 text.
                    if (flag is not ("utf-8" or "utf8"))
                        throw new FormatException($"Unsupported text flag \"{flag}\" on text row {id}");
                }

                texts[id] = row.Required("old_text");
            },
        }, cancellationToken);

        // Edit timestamps are only used to give the imported pages sensible creation and update times
        var firstEdits = new Dictionary<int, DateTime>();
        foreach (var (_, (pageId, timestamp)) in revisions)
        {
            if (!firstEdits.TryGetValue(pageId, out var existing) || timestamp < existing)
                firstEdits[pageId] = timestamp;
        }

        var result = new List<MediaWikiPage>(pages.Count);
        foreach (var page in pages)
        {
            var textId = pageTextIds[page.Id];

            if (!texts.TryGetValue(textId, out var text))
                throw new FormatException($"Missing text row {textId} for page {page.Namespace}:{page.Title}");

            var lastEdit = revisions.TryGetValue(page.LatestRevision, out var latest) ?
                latest.Timestamp :
                DateTime.UtcNow;

            result.Add(new MediaWikiPage(page.Namespace, page.Title, page.IsRedirect, text,
                pageModels[page.Id], firstEdits.GetValueOrDefault(page.Id, lastEdit), lastEdit,
                redirects.GetValueOrDefault(page.Id)));
        }

        return new MediaWikiDump(result, images);
    }

    private record RawPage(int Id, int Namespace, string Title, bool IsRedirect, long LatestRevision,
        string? ContentModel);
}

public record MediaWikiPage(int Namespace, string Title, bool IsRedirect, string Text, string ContentModel,
    DateTime FirstEdit, DateTime LastEdit, MediaWikiRedirect? Redirect)
{
    public string DisplayTitle => MediaWikiTitle.ToDisplayTitle(Title);
}

public record MediaWikiRedirect(int Namespace, string Title, string? Fragment, string? Interwiki);

public record MediaWikiImage(string Name, int Width, int Height, string Sha1Base36)
{
    /// <summary>
    ///   Converts a raw SHA-1 hash into the zero-padded base 36 format MediaWiki stores in <c>img_sha1</c>
    /// </summary>
    public static string ToSha1Base36(byte[] sha1)
    {
        var value = new BigInteger(sha1, isUnsigned: true, isBigEndian: true);

        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var builder = new StringBuilder();
        while (value > 0)
        {
            builder.Insert(0, digits[(int)(value % 36)]);
            value /= 36;
        }

        return builder.ToString().PadLeft(31, '0');
    }

    /// <summary>
    ///   Gets the relative path of the original file within the MediaWiki <c>images</c> folder. MediaWiki uses
    ///   by default (<c>$wgHashedUploadDirectory</c>) a two-level folder structure based on the MD5 of the name.
    /// </summary>
    public string GetRelativePath()
    {
        var hash = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(Name)));

        return $"{hash[..1]}/{hash[..2]}/{Name}";
    }

    /// <summary>
    ///   Checks the SHA-1 of the file data against the one MediaWiki stored (in base 36)
    /// </summary>
    public bool MatchesHash(byte[] sha1)
    {
        if (string.IsNullOrEmpty(Sha1Base36))
            return true;

        return ToSha1Base36(sha1) == Sha1Base36;
    }
}
