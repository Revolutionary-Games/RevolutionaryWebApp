namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

/// <summary>
///   MediaWiki namespace numbers and title normalization helpers
/// </summary>
public static partial class MediaWikiTitle
{
    public const int MainNamespace = 0;
    public const int TalkNamespace = 1;
    public const int UserNamespace = 2;
    public const int UserTalkNamespace = 3;
    public const int ProjectNamespace = 4;
    public const int FileNamespace = 6;
    public const int MediaWikiNamespace = 8;
    public const int TemplateNamespace = 10;
    public const int HelpNamespace = 12;
    public const int CategoryNamespace = 14;

    /// <summary>
    ///   The old wiki configured a custom "Private" namespace (<c>$wgExtraNamespaces[100]</c>) for pages only visible
    ///   to developers
    /// </summary>
    public const int PrivateNamespace = 100;

    /// <summary>
    ///   Pseudo namespace for <c>[[Media:File.png]]</c> links
    /// </summary>
    public const int MediaNamespace = -2;

    public const int SpecialNamespace = -1;

    private static readonly Dictionary<string, int> NamespacePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Talk"] = TalkNamespace,
        ["User"] = UserNamespace,
        ["User_talk"] = UserTalkNamespace,
        ["Project"] = ProjectNamespace,
        ["File"] = FileNamespace,
        ["Image"] = FileNamespace,
        ["MediaWiki"] = MediaWikiNamespace,
        ["Template"] = TemplateNamespace,
        ["Help"] = HelpNamespace,
        ["Category"] = CategoryNamespace,
        ["Private"] = PrivateNamespace,
        ["Media"] = MediaNamespace,
        ["Special"] = SpecialNamespace,
    };

    /// <summary>
    ///   Converts a title as written in wikitext into the database key form (underscores instead of spaces, first
    ///   letter capitalized as the old wiki used the default <c>$wgCapitalLinks = true</c>)
    /// </summary>
    public static string ToDbKey(string title)
    {
        var key = RepeatedUnderscores().Replace(title.Trim().Replace(' ', '_'), "_").Trim('_');

        if (key.Length == 0)
            return key;

        if (char.IsLower(key[0]))
            key = char.ToUpperInvariant(key[0]) + key[1..];

        return key;
    }

    public static string ToDisplayTitle(string dbKey)
    {
        return dbKey.Replace('_', ' ');
    }

    /// <summary>
    ///   Splits a link target like <c>Category:Foo bar</c> into a namespace and a database key
    /// </summary>
    public static (int Namespace, string DbKey) Parse(string target)
    {
        target = target.Trim();

        var separator = target.IndexOf(':');
        if (separator > 0)
        {
            var prefix = target[..separator].Trim().Replace(' ', '_');
            if (NamespacePrefixes.TryGetValue(prefix, out var ns))
                return (ns, ToDbKey(target[(separator + 1)..]));
        }

        return (MainNamespace, ToDbKey(target));
    }

    /// <summary>
    ///   Splits a link or redirect target like <c>Foo#Section</c> into the title and the fragment part. Both are
    ///   trimmed and an empty fragment is returned as null.
    /// </summary>
    public static (string Title, string? Fragment) SplitFragment(string target)
    {
        var hash = target.IndexOf('#');
        if (hash < 0)
            return (target.Trim(), null);

        var fragment = target[(hash + 1)..].Trim();
        return (target[..hash].Trim(), fragment.Length > 0 ? fragment : null);
    }

    [GeneratedRegex("_+")]
    private static partial Regex RepeatedUnderscores();
}
