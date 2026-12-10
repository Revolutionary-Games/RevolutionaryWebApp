namespace RevolutionaryWebApp.Server.Models.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Pages;
using Shared.Notifications;
using Utilities;

/// <summary>
///   Redirect from an unused wiki permalink to a wiki page or category (pages always take precedence)
/// </summary>
public class WikiRedirect : IUpdateNotifications
{
    public WikiRedirect(string fromSlug, string target)
    {
        FromSlug = fromSlug;
        Target = target;
    }

    [Key]
    [AllowSortingBy]
    [MaxLength(AppInfo.MaxPagePermalinkLength)]
    public string FromSlug { get; set; }

    /// <summary>
    ///   See <see cref="WikiRedirectDTO.Target"/>
    /// </summary>
    [Required]
    [AllowSortingBy]
    [MaxLength(AppInfo.MaxWikiRedirectTargetLength)]
    [UpdateFromClientRequest]
    public string Target { get; set; }

    [AllowSortingBy]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [AllowSortingBy]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public WikiRedirectDTO GetDTO()
    {
        return new WikiRedirectDTO
        {
            FromSlug = FromSlug,
            Target = Target,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
        };
    }

    public IEnumerable<Tuple<SerializedNotification, string>> GetNotifications(EntityState entityState)
    {
        yield return new Tuple<SerializedNotification, string>(new WikiRedirectListUpdated
        {
            Item = GetDTO(),
            Type = entityState.ToChangeType(),
        }, NotificationGroups.WikiRedirectListUpdated);
    }
}
