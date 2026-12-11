namespace RevolutionaryWebApp.Shared.Models.Pages;

using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using DevCenterCommunication.Models;
using Utilities;

public class WikiRedirectDTO : IIdentifiable
{
    /// <summary>
    ///   Wiki permalink that is redirected (only used when no page has this permalink)
    /// </summary>
    [Required]
    [StringLength(AppInfo.MaxPagePermalinkLength, MinimumLength = 1)]
    public string FromSlug { get; set; } = string.Empty;

    /// <summary>
    ///   Target page permalink, optionally with a section (<c>Page#section-name</c>), or a category
    ///   (<c>Category:Permalink</c>)
    /// </summary>
    [Required]
    [StringLength(AppInfo.MaxWikiRedirectTargetLength, MinimumLength = 1)]
    public string Target { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    [JsonIgnore]
    public long Id => StableHash.Hash(FromSlug);
}
